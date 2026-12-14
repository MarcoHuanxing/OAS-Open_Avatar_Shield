using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Zero-CRT 16x16 Feistel tile shuffle + per-tile 6-way RGB channel permutation on main textures.
    /// Supports both lilToon companion shaders and built-in OpenAvatarShield Toon via _OasMainTex
    /// slot isolation (placing a tiny 16x16 decoy texture in stock _MainTex) plus optional DXT5
    /// compression on 64-multiple dimensions so 4x4 compression blocks align with 16x16 Feistel tiles.
    /// </summary>
    internal sealed class TextureScramblePass : Pass<TextureScramblePass>
    {
        public const string TexEncryptedPropertyName = "_OasTexEncrypted";
        public const string MainTexPropertyName = "_MainTex";
        public const string OasMainTexPropertyName = "_OasMainTex";

        // lilToon runtime HLSL feature-toggle float -> texture slots that are inert when toggle < 0.5
        // yet would still pull unencrypted original textures into .vrca if left assigned.
        // Note: Outline/Fur/Dissolve are controlled by shader variant or _DissolveParams.x (not _UseOutline/_UseFur/_UseDissolve),
        // so they are checked separately below.
        private static readonly (string ToggleProp, string[] TexSlots)[] DisabledFeatureTextureSlots =
        {
            ("_UseShadow", new[] { "_ShadowColorTex", "_Shadow2ndColorTex", "_Shadow3rdColorTex", "_ShadowBorderMask", "_ShadowBlurMask", "_ShadowStrengthMask" }),
            ("_UseBacklight", new[] { "_BacklightColorTex" }),
            ("_UseMain2ndTex", new[] { "_Main2ndTex", "_Main2ndBlendMask" }),
            ("_UseMain3rdTex", new[] { "_Main3rdTex", "_Main3rdBlendMask" }),
            ("_UseEmission", new[] { "_EmissionMap", "_EmissionBlendMask" }),
            ("_UseEmission2nd", new[] { "_Emission2ndMap", "_Emission2ndBlendMask" }),
            ("_UseRim", new[] { "_RimColorTex" }),
            ("_UseMatCap", new[] { "_MatCapTex", "_MatCapBlendMask", "_MatCapBumpMap" }),
            ("_UseMatCap2nd", new[] { "_MatCap2ndTex", "_MatCap2ndBlendMask", "_MatCap2ndBumpMap" }),
            ("_UseBumpMap", new[] { "_BumpMap" }),
            ("_UseBump2ndMap", new[] { "_Bump2ndMap", "_Bump2ndScaleMask" }),
            ("_UseReflection", new[] { "_SmoothnessTex", "_MetallicGlossMap", "_ReflectionColorTex" }),
            ("_UseGlitter", new[] { "_GlitterColorTex" })
        };

        private static readonly string[] OutlineTextureSlots = { "_OutlineTex", "_OutlineWidthMask", "_OutlineVectorTex" };
        private static readonly string[] FurTextureSlots = { "_FurNoiseMask", "_FurMask", "_FurLengthMask" };
        private static readonly string[] DissolveTextureSlots = { "_DissolveMask", "_DissolveNoiseMask" };

        public override string DisplayName => "OpenAvatarShield: 0-CRT Feistel Texture Encryption";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null)
            {
                return;
            }
            if (!state.Options.encryptMainTextures || state.AllClonedMaterials.Count == 0)
            {
                return;
            }

            if (state.AnimatedMaterialProperties != null && state.AnimatedMaterialProperties.Contains(MainTexPropertyName))
            {
                return;
            }

            var encryptedBySource = new Dictionary<Texture2D, Texture2D>();
            Texture2D sharedDecoyTex = null;

            for (int m = 0; m < state.AllClonedMaterials.Count; m++)
            {
                Material mat = state.AllClonedMaterials[m];
                if (mat == null || !mat.HasProperty(TexEncryptedPropertyName) || !mat.HasProperty(MainTexPropertyName))
                {
                    continue;
                }

                Texture2D srcTex = mat.GetTexture(MainTexPropertyName) as Texture2D;
                if (srcTex == null)
                {
                    mat.SetFloat(TexEncryptedPropertyName, 0f);
                    continue;
                }

                if (srcTex.width < 64 || srcTex.height < 64 || (srcTex.width % 16) != 0 || (srcTex.height % 16) != 0)
                {
                    Debug.LogWarning(
                        $"[OpenAvatarShield] Skipping texture encryption for '{srcTex.name}' ({srcTex.width}x{srcTex.height}): " +
                        "dimensions must be multiples of 16 and >= 64.");
                    mat.SetFloat(TexEncryptedPropertyName, 0f);
                    continue;
                }

                if (!encryptedBySource.TryGetValue(srcTex, out Texture2D encTex))
                {
                    encTex = EncryptTexture2D(
                        srcTex,
                        state.XteaK0,
                        state.XteaK1,
                        state.XteaK2,
                        state.XteaK3,
                        state.Options.compressEncryptedTextures);
                    context.AssetSaver.SaveAsset(encTex);
                    ObjectRegistry.RegisterReplacedObject(srcTex, encTex);
                    encryptedBySource[srcTex] = encTex;
                    state.EncryptedTextures.Add(encTex);
                    state.EncryptedTextureCount++;
                }

                if (state.Options.isolateMainTexSlot && mat.HasProperty(OasMainTexPropertyName))
                {
                    if (sharedDecoyTex == null)
                    {
                        sharedDecoyTex = CreateDecoyTexture(state.OscSaltLo, state.OscSaltHi);
                        context.AssetSaver.SaveAsset(sharedDecoyTex);
                        state.EncryptedTextures.Add(sharedDecoyTex);
                    }
                    mat.SetTexture(OasMainTexPropertyName, encTex);
                    mat.SetTexture(MainTexPropertyName, sharedDecoyTex);
                }
                else
                {
                    mat.SetTexture(MainTexPropertyName, encTex);
                }

                mat.SetFloat(TexEncryptedPropertyName, 1.0f);
            }

            if (encryptedBySource.Count > 0)
            {
                var encryptedSources = new HashSet<Texture2D>(encryptedBySource.Keys);
                ScrubAndAuditLeakedTextureRefs(state.AllClonedMaterials, encryptedSources, state.AnimatedMaterialProperties);
            }
        }

        private static void TryScrubSlotsIfMatch(
            Material mat,
            string[] slots,
            HashSet<Texture2D> encryptedSources,
            HashSet<string> slotsToPurge)
        {
            for (int s = 0; s < slots.Length; s++)
            {
                string slot = slots[s];
                if (mat.HasProperty(slot) && mat.GetTexture(slot) is Texture2D t && encryptedSources.Contains(t))
                {
                    mat.SetTexture(slot, null);
                    slotsToPurge.Add(slot);
                }
            }
        }

        private static void ScrubAndAuditLeakedTextureRefs(
            List<Material> clonedMaterials,
            HashSet<Texture2D> encryptedSources,
            HashSet<string> animatedProperties)
        {
            for (int m = 0; m < clonedMaterials.Count; m++)
            {
                Material mat = clonedMaterials[m];
                if (mat == null)
                {
                    continue;
                }

                // 1. Purge hidden SRP aliases (_BaseMap, _BaseColorMap, _BaseColor) and undeclared orphan m_TexEnvs.
                MaterialPatchPass.SanitizeClonedMaterialAliases(mat);

                // 2. Clear disabled lilToon feature slots that still reference any encrypted source texture.
                var slotsToPurge = new HashSet<string>(System.StringComparer.Ordinal);
                for (int f = 0; f < DisabledFeatureTextureSlots.Length; f++)
                {
                    var (toggleProp, texSlots) = DisabledFeatureTextureSlots[f];
                    if ((animatedProperties != null && animatedProperties.Contains(toggleProp)) ||
                        !mat.HasProperty(toggleProp) ||
                        mat.GetFloat(toggleProp) >= 0.5f)
                    {
                        continue;
                    }
                    TryScrubSlotsIfMatch(mat, texSlots, encryptedSources, slotsToPurge);
                }

                string shaderName = mat.shader != null ? mat.shader.name : string.Empty;

                bool outlineActive = shaderName.IndexOf("Outline", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || (mat.HasProperty("_UseOutline") && mat.GetFloat("_UseOutline") >= 0.5f)
                    || (animatedProperties != null && animatedProperties.Contains("_UseOutline"));
                if (!outlineActive)
                {
                    TryScrubSlotsIfMatch(mat, OutlineTextureSlots, encryptedSources, slotsToPurge);
                }

                if (shaderName.IndexOf("Fur", System.StringComparison.OrdinalIgnoreCase) < 0)
                {
                    TryScrubSlotsIfMatch(mat, FurTextureSlots, encryptedSources, slotsToPurge);
                }

                if (mat.HasProperty("_DissolveParams") &&
                    Mathf.Abs(mat.GetVector("_DissolveParams").x) < 0.5f &&
                    (animatedProperties == null || !animatedProperties.Contains("_DissolveParams")))
                {
                    TryScrubSlotsIfMatch(mat, DissolveTextureSlots, encryptedSources, slotsToPurge);
                }

                // 3. Remove purged disabled slots from m_SavedProperties.m_TexEnvs and audit any remaining active slot leaks.
                var so = new SerializedObject(mat);
                so.Update();
                bool modified = false;
                SerializedProperty texEnvs = so.FindProperty("m_SavedProperties.m_TexEnvs");
                if (texEnvs != null && texEnvs.isArray)
                {
                    for (int i = texEnvs.arraySize - 1; i >= 0; i--)
                    {
                        SerializedProperty elem = texEnvs.GetArrayElementAtIndex(i);
                        string propName = elem.FindPropertyRelative("first")?.stringValue;
                        SerializedProperty texRef = elem.FindPropertyRelative("second.m_Texture");
                        if (string.IsNullOrEmpty(propName) || texRef == null)
                        {
                            continue;
                        }

                        if (slotsToPurge.Contains(propName))
                        {
                            texRef.objectReferenceValue = null;
                            texEnvs.DeleteArrayElementAtIndex(i);
                            modified = true;
                            continue;
                        }

                        if (propName != OasMainTexPropertyName &&
                            propName != MainTexPropertyName &&
                            texRef.objectReferenceValue is Texture2D leaked &&
                            encryptedSources.Contains(leaked))
                        {
                            Debug.LogWarning(
                                $"[OpenAvatarShield] 警告：材质 '{mat.name}' 的启用槽位 '{propName}' 仍引用了未加密原贴图 '{leaked.name}'，" +
                                "原图可能会被打包进 .vrca（如需完全防抠图，请为该槽位换用独立贴图或关闭对应功能）。");
                        }
                    }
                }

                if (modified)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                EditorUtility.SetDirty(mat);
            }
        }

        internal static uint Feistel8(uint tileIdx, uint k0, uint k1, uint k2, uint k3)
        {
            uint L = (tileIdx >> 4) & 15u;
            uint R = tileIdx & 15u;

            for (int r = 0; r < 4; r++)
            {
                uint rk = SelectKey(k0, k1, k2, k3, (uint)r);
                uint f = (((R * 11u + 5u) ^ (rk >> (r * 5))) + ((rk >> (r * 3 + 7)) & 15u)) & 15u;
                uint nextR = (L ^ f) & 15u;
                L = R;
                R = nextR;
            }

            return (L << 4) | R;
        }

        internal static Color32 PermuteRgb(Color32 c, uint p)
        {
            switch (p)
            {
                case 1u: return new Color32(c.r, c.b, c.g, c.a);
                case 2u: return new Color32(c.g, c.r, c.b, c.a);
                case 3u: return new Color32(c.g, c.b, c.r, c.a);
                case 4u: return new Color32(c.b, c.r, c.g, c.a);
                case 5u: return new Color32(c.b, c.g, c.r, c.a);
                default: return c;
            }
        }

        private static Texture2D CreateDecoyTexture(uint saltLo, uint saltHi)
        {
            const int size = 16;
            var pixels = new Color32[size * size];
            uint h = saltLo ^ (saltHi * 2654435761u) ^ 0x51A7F00Du;
            for (int i = 0; i < pixels.Length; i++)
            {
                h ^= h << 13;
                h ^= h >> 17;
                h ^= h << 5;
                byte r = (byte)(32 + (h & 0x7F));
                byte g = (byte)(32 + ((h >> 8) & 0x7F));
                byte b = (byte)(32 + ((h >> 16) & 0x7F));
                pixels[i] = new Color32(r, g, b, 255);
            }

            var decoy = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "OAS_Decoy_Tex",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Point
            };
            decoy.SetPixels32(pixels);
            decoy.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return decoy;
        }

        private static Texture2D EncryptTexture2D(
            Texture2D src,
            uint k0,
            uint k1,
            uint k2,
            uint k3,
            bool compress)
        {
            int w = src.width;
            int h = src.height;
            Color32[] srcPixels = ReadPixelsNonDestructive(src);
            var dstPixels = new Color32[w * h];

            int tileW = w / 16;
            int tileH = h / 16;

            for (int ty = 0; ty < 16; ty++)
            {
                for (int tx = 0; tx < 16; tx++)
                {
                    uint origIdx = (uint)((ty << 4) | tx);
                    uint dstIdx = Feistel8(origIdx, k0, k1, k2, k3);
                    int dstTx = (int)(dstIdx & 15u);
                    int dstTy = (int)(dstIdx >> 4);
                    uint cPerm = (k0 ^ k1 ^ (origIdx * 73u)) % 6u;

                    int srcBaseX = tx * tileW;
                    int srcBaseY = ty * tileH;
                    int dstBaseX = dstTx * tileW;
                    int dstBaseY = dstTy * tileH;

                    for (int py = 0; py < tileH; py++)
                    {
                        int srcRow = (srcBaseY + py) * w + srcBaseX;
                        int dstRow = (dstBaseY + py) * w + dstBaseX;
                        for (int px = 0; px < tileW; px++)
                        {
                            dstPixels[dstRow + px] = PermuteRgb(srcPixels[srcRow + px], cPerm);
                        }
                    }
                }
            }

            var outTex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true, linear: false)
            {
                name = src.name + "_OAS_Tex",
                wrapMode = src.wrapMode,
                filterMode = src.filterMode,
                anisoLevel = src.anisoLevel
            };
            outTex.SetPixels32(dstPixels);

            bool canCompress = compress && (w % 64) == 0 && (h % 64) == 0;
            if (canCompress)
            {
                // Texture must stay readable until EditorUtility.CompressTexture finishes
                outTex.Apply(updateMipmaps: true, makeNoLongerReadable: false);
                EditorUtility.CompressTexture(outTex, TextureFormat.DXT5, TextureCompressionQuality.Normal);
                outTex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            }
            else
            {
                outTex.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            }

            return outTex;
        }

        private static Color32[] ReadPixelsNonDestructive(Texture2D src)
        {
            if (src.isReadable)
            {
                return src.GetPixels32();
            }

            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(
                src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                var tmp = new Texture2D(src.width, src.height, TextureFormat.RGBA32, mipChain: false, linear: false);
                tmp.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
                tmp.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                Color32[] pixels = tmp.GetPixels32();
                Object.DestroyImmediate(tmp);
                return pixels;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static uint SelectKey(uint k0, uint k1, uint k2, uint k3, uint idx)
        {
            switch (idx & 3u)
            {
                case 0u: return k0;
                case 1u: return k1;
                case 2u: return k2;
                default: return k3;
            }
        }
    }
}
