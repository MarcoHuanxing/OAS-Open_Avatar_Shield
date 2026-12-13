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
                Debug.Log(
                    "[OpenAvatarShield] 检测到模型动画切换了 _MainTex（贴图换装动画），已自动跳过主贴图加密以免破坏动画切换。");
                return;
            }

            var encryptedBySource = new Dictionary<Texture2D, Texture2D>();
            var pixelsBySource = new Dictionary<Texture2D, Color32[]>();
            var hasAlphaBySource = new Dictionary<Texture2D, bool>();
            var alphaDecoyBySource = new Dictionary<Texture2D, Texture2D>();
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

                if (!pixelsBySource.TryGetValue(srcTex, out Color32[] srcPixels))
                {
                    srcPixels = ReadPixelsNonDestructive(srcTex);
                    pixelsBySource[srcTex] = srcPixels;
                    hasAlphaBySource[srcTex] = HasMeaningfulAlpha(srcPixels);
                }

                bool needsAlphaOutlineGuard = IsAlphaCutoutOrTransparentMaterial(mat) && hasAlphaBySource[srcTex];
                bool hasOasSlot = mat.HasProperty(OasMainTexPropertyName);
                if (needsAlphaOutlineGuard && !hasOasSlot)
                {
                    Debug.LogWarning(
                        $"[OpenAvatarShield] 跳过透明/镂空材质 '{mat.name}' 的主贴图加密：着色器缺少 '{OasMainTexPropertyName}' 槽位，避免破坏描边与阴影剔除。");
                    mat.SetFloat(TexEncryptedPropertyName, 0f);
                    continue;
                }

                if (!encryptedBySource.TryGetValue(srcTex, out Texture2D encTex))
                {
                    encTex = EncryptTexture2D(
                        srcTex,
                        srcPixels,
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

                if (needsAlphaOutlineGuard && hasOasSlot)
                {
                    if (!alphaDecoyBySource.TryGetValue(srcTex, out Texture2D alphaDecoy))
                    {
                        alphaDecoy = CreateAlphaPreservingDecoyTexture(
                            srcTex,
                            srcPixels,
                            state.OscSaltLo,
                            state.OscSaltHi,
                            state.Options.compressEncryptedTextures);
                        context.AssetSaver.SaveAsset(alphaDecoy);
                        state.EncryptedTextures.Add(alphaDecoy);
                        alphaDecoyBySource[srcTex] = alphaDecoy;
                    }
                    mat.SetTexture(OasMainTexPropertyName, encTex);
                    mat.SetTexture(MainTexPropertyName, alphaDecoy);
                }
                else if (state.Options.isolateMainTexSlot && hasOasSlot)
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

        private static bool IsAlphaCutoutOrTransparentMaterial(Material mat)
        {
            if (mat == null)
            {
                return false;
            }
            if (mat.renderQueue >= 2450)
            {
                return true;
            }
            string shName = mat.shader != null ? mat.shader.name : string.Empty;
            if (!string.IsNullOrEmpty(shName))
            {
                if (shName.IndexOf("Cutout", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shName.IndexOf("Transparent", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shName.IndexOf("Fur", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shName.IndexOf("Refraction", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shName.IndexOf("Gem", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    shName.IndexOf("FakeShadow", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            string renderType = mat.GetTag("RenderType", false, string.Empty);
            if (!string.IsNullOrEmpty(renderType) &&
                (renderType.IndexOf("Transparent", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                 renderType.IndexOf("Cutout", System.StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
            return false;
        }

        private static bool HasMeaningfulAlpha(Color32[] pixels)
        {
            if (pixels == null)
            {
                return false;
            }
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a < 250)
                {
                    return true;
                }
            }
            return false;
        }

        private static Texture2D CreateAlphaPreservingDecoyTexture(
            Texture2D src,
            Color32[] srcPixels,
            uint saltLo,
            uint saltHi,
            bool compress)
        {
            int w = src.width;
            int h = src.height;
            var pixels = new Color32[srcPixels.Length];
            uint hash = saltLo ^ (saltHi * 2654435761u) ^ 0xA1F4D00Du;
            for (int i = 0; i < pixels.Length; i++)
            {
                hash ^= hash << 13;
                hash ^= hash >> 17;
                hash ^= hash << 5;
                byte r = (byte)(32 + (hash & 0x7F));
                byte g = (byte)(32 + ((hash >> 8) & 0x7F));
                byte b = (byte)(32 + ((hash >> 16) & 0x7F));
                pixels[i] = new Color32(r, g, b, srcPixels[i].a);
            }

            var decoy = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true, linear: false)
            {
                name = src.name + "_OAS_AlphaDecoy",
                wrapMode = src.wrapMode,
                filterMode = src.filterMode,
                anisoLevel = src.anisoLevel
            };
            decoy.SetPixels32(pixels);

            bool canCompress = compress && (w % 4) == 0 && (h % 4) == 0;
            if (canCompress)
            {
                decoy.Apply(updateMipmaps: true, makeNoLongerReadable: false);
                EditorUtility.CompressTexture(decoy, TextureFormat.DXT5, TextureCompressionQuality.Normal);
                decoy.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            }
            else
            {
                decoy.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            }

            return decoy;
        }

        private static Texture2D EncryptTexture2D(
            Texture2D src,
            Color32[] srcPixels,
            uint k0,
            uint k1,
            uint k2,
            uint k3,
            bool compress)
        {
            int w = src.width;
            int h = src.height;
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
