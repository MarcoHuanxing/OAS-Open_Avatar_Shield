using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones materials on protected renderers purely in memory (zero AssetDatabase writes), binds
    /// 56-bit OSC XTEA shader properties (locked at 0 in upload builds), and optionally obfuscates
    /// static (un-animated) material parameters (_MainTex_ST, _Color) to defeat stock-shader revert.
    /// </summary>
    internal sealed class MaterialPatchPass : Pass<MaterialPatchPass>
    {
        private const string FallbackOscShaderName = "OpenAvatarShield/Toon (OSC XTEA)";
        public const string MatObfuscatedPropertyName = "_OasMatObfuscated";

        // Hidden SRP / pipeline-conversion alias properties declared by stock lilToon (never sampled in VRChat BRP)
        // that mirror _MainTex / _Color and would otherwise leak unencrypted originals into .vrca.
        private static readonly HashSet<string> HiddenAliasTextureProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            "_BaseMap",
            "_BaseColorMap",
            "_Albedo",
            "_MainTexture",
            "_DiffuseTex"
        };

        private static readonly HashSet<string> HiddenAliasColorProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            "_BaseColor"
        };

        public override string DisplayName => "OpenAvatarShield: Bind Shader Parameters & Lock Materials";

        /// <summary>
        /// Copies every active property that exists in BOTH shaders (matching name and type) from src to dst
        /// without replacing dst's property sheet or inheriting orphan m_SavedProperties / hidden SRP aliases.
        /// </summary>
        public static void CopyCommonProperties(Material dst, Material src)
        {
            Shader ss = src.shader;
            int n = ss.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                string name = ss.GetPropertyName(i);
                if (HiddenAliasTextureProperties.Contains(name) || HiddenAliasColorProperties.Contains(name))
                {
                    continue;
                }
                if (!dst.HasProperty(name))
                {
                    continue;
                }
                int di = dst.shader.FindPropertyIndex(name);
                if (di < 0 || dst.shader.GetPropertyType(di) != ss.GetPropertyType(i))
                {
                    continue;
                }
                switch (ss.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        dst.SetColor(name, src.GetColor(name));
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        dst.SetVector(name, src.GetVector(name));
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        dst.SetFloat(name, src.GetFloat(name));
                        break;
#if UNITY_2021_1_OR_NEWER
                    case UnityEngine.Rendering.ShaderPropertyType.Int:
                        dst.SetInteger(name, src.GetInteger(name));
                        break;
#endif
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        dst.SetTexture(name, src.GetTexture(name));
                        dst.SetTextureOffset(name, src.GetTextureOffset(name));
                        dst.SetTextureScale(name, src.GetTextureScale(name));
                        break;
                }
            }
            dst.shaderKeywords = src.shaderKeywords;
            dst.renderQueue = src.renderQueue;
            dst.enableInstancing = src.enableInstancing;
            dst.doubleSidedGI = src.doubleSidedGI;
            dst.globalIlluminationFlags = src.globalIlluminationFlags;
        }

        /// <summary>
        /// Strips hidden SRP/fallback aliases (_BaseMap, _BaseColorMap, _BaseColor, etc.) and any undeclared
        /// orphan m_SavedProperties.m_TexEnvs / m_Colors entries so unencrypted textures never leak into .vrca.
        /// </summary>
        internal static void SanitizeClonedMaterialAliases(Material mat)
        {
            if (mat == null)
            {
                return;
            }

            foreach (string texName in HiddenAliasTextureProperties)
            {
                if (mat.HasProperty(texName))
                {
                    mat.SetTexture(texName, null);
                    mat.SetTextureScale(texName, Vector2.one);
                    mat.SetTextureOffset(texName, Vector2.zero);
                }
            }
            foreach (string colName in HiddenAliasColorProperties)
            {
                if (mat.HasProperty(colName))
                {
                    mat.SetColor(colName, Color.white);
                }
            }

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
                    if (string.IsNullOrEmpty(propName))
                    {
                        continue;
                    }
                    if (HiddenAliasTextureProperties.Contains(propName) || !mat.HasProperty(propName))
                    {
                        SerializedProperty texRef = elem.FindPropertyRelative("second.m_Texture");
                        if (texRef != null)
                        {
                            texRef.objectReferenceValue = null;
                        }
                        texEnvs.DeleteArrayElementAtIndex(i);
                        modified = true;
                    }
                }
            }

            SerializedProperty colors = so.FindProperty("m_SavedProperties.m_Colors");
            if (colors != null && colors.isArray)
            {
                for (int i = colors.arraySize - 1; i >= 0; i--)
                {
                    SerializedProperty elem = colors.GetArrayElementAtIndex(i);
                    string propName = elem.FindPropertyRelative("first")?.stringValue;
                    if (string.IsNullOrEmpty(propName))
                    {
                        continue;
                    }
                    if (HiddenAliasColorProperties.Contains(propName) || !mat.HasProperty(propName))
                    {
                        colors.DeleteArrayElementAtIndex(i);
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(mat);
        }

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.ProtectedRenderers.Count == 0)
            {
                return;
            }

            Shader fallbackShader = state.Options.autoSwapUnsupportedShaders
                ? Shader.Find(FallbackOscShaderName)
                : null;

            state.AnimatedMaterialProperties = AnimatedPropertyScanner.CollectAnimatedMaterialProperties(context.AvatarRootObject);
            var clonedBySource = new Dictionary<Material, Material>();

            string requiredProp = MeshScramblePass.OscSaltLoPropertyName;
            bool loggedStaleLilToonError = false;

            foreach (var renderer in state.ProtectedRenderers)
            {
                if (renderer == null || state.IsExcludedRenderer(renderer))
                {
                    continue;
                }

                var srcMats = renderer.sharedMaterials;
                if (srcMats == null || srcMats.Length == 0)
                {
                    continue;
                }

                var patchedMats = new Material[srcMats.Length];
                for (int i = 0; i < srcMats.Length; i++)
                {
                    Material src = srcMats[i];
                    if (src == null)
                    {
                        patchedMats[i] = null;
                        continue;
                    }

                    if (!clonedBySource.TryGetValue(src, out Material clone))
                    {
                        Shader targetShader = src.shader;
                        if (!src.HasProperty(requiredProp))
                        {
                            if (state.Options.autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(src.shader))
                            {
                                if (!loggedStaleLilToonError && !LilToonAdapter.HasGeneratedCompanionShader())
                                {
                                    loggedStaleLilToonError = true;
                                    string health = LilToonAdapter.GetCompanionHealthSummary();
                                    Debug.LogError(
                                        $"[OpenAvatarShield] lilToon 附带着色器未就绪（{health}）。" +
                                        "请先退出运行模式，在 AvatarShieldConfig 上点击「生成 / 刷新 lilToon 附带着色器」，确认 Console 打印「编译错误=0, 缺属性=0」后再进入 Play Mode！");
                                }

                                Shader lilCompanion = LilToonAdapter.TryResolveCompanionShader(src.shader, allowGenerate: false);
                                if (lilCompanion != null)
                                {
                                    targetShader = lilCompanion;
                                }
                                else
                                {
                                    Debug.LogError(
                                        $"[OpenAvatarShield] 未找到 '{src.shader.name}' 对应的 lilToon 附带着色器。" +
                                        "请先在 Edit Mode 下点击 Inspector 里的「生成 / 刷新 lilToon 附带着色器」（或菜单 Tools > OpenAvatarShield）。");
                                }
                            }
                            else if (fallbackShader != null)
                            {
                                targetShader = fallbackShader;
                            }
                        }

                        // Construct a standalone non-variant Material directly from targetShader in memory.
                        // Always use CopyCommonProperties (never CopyPropertiesFromMaterial) so orphan
                        // m_SavedProperties.m_TexEnvs and hidden SRP aliases (_BaseMap/_BaseColorMap) are never inherited.
                        clone = new Material(targetShader);
                        bool hasPropBeforeCopy = clone.HasProperty(requiredProp);
                        CopyCommonProperties(clone, src);
                        SanitizeClonedMaterialAliases(clone);
                        clone.name = src.name + "_OAS";
                        clone.renderQueue = src.renderQueue;
                        clone.enableInstancing = src.enableInstancing;
                        clone.doubleSidedGI = src.doubleSidedGI;
                        clone.globalIlluminationFlags = src.globalIlluminationFlags;

                        if (targetShader != src.shader && !clone.HasProperty(requiredProp))
                        {
                            bool srcIsVariant = false;
#if UNITY_2022_1_OR_NEWER
                            srcIsVariant = src.isVariant;
#endif
                            string diag = LilToonAdapter.DescribeShaderDiagnostics(targetShader, requiredProp);
                            Debug.LogError(
                                $"[OpenAvatarShield] 材质 '{src.name}' (isVariant={srcIsVariant}) 使用着色器 '{targetShader.name}' 创建后仍缺少属性 '{requiredProp}'！" +
                                $"（beforeCopy={hasPropBeforeCopy}, cloneShader='{clone.shader?.name}', {diag}）");
                        }

                        // Raw Unity Play Mode does not run VRCAvatarDescriptor FX unless Gesture Manager runs.
                        // When allowPlayModeLocalUnlock is checked in Play Mode (NEVER during upload builds),
                        // bind the ephemeral Play Mode key directly so preview decrypts immediately.
                        bool playModeDirectUnlock = state.IsPlayMode && state.Options.allowPlayModeLocalUnlock;

                        if (clone.HasProperty(MeshScramblePass.OscSaltLoPropertyName))
                        {
                            clone.SetFloat(MeshScramblePass.OscSaltLoPropertyName, state.OscSaltLo);
                        }
                        if (clone.HasProperty(MeshScramblePass.OscSaltHiPropertyName))
                        {
                            clone.SetFloat(MeshScramblePass.OscSaltHiPropertyName, state.OscSaltHi);
                        }
                        for (int b = 0; b < 8; b++)
                        {
                            string keyProp = MeshScramblePass.KeyPropertyName + b;
                            if (clone.HasProperty(keyProp))
                            {
                                clone.SetFloat(keyProp, playModeDirectUnlock ? (float)state.OscKeyLimbs[b] : 0f);
                            }
                        }
                        if (clone.HasProperty(MeshScramblePass.AmpScalePropertyName))
                        {
                            clone.SetFloat(MeshScramblePass.AmpScalePropertyName, 1.0f);
                        }
                        if (clone.HasProperty(MatObfuscatedPropertyName))
                        {
                            int obfMask = 0;
                            if (state.Options.obfuscateMaterialParams)
                            {
                                obfMask = ApplyStaticMaterialObfuscation(clone, state);
                                if (obfMask != 0)
                                {
                                    state.ObfuscatedMaterialCount++;
                                }
                            }
                            clone.SetFloat(MatObfuscatedPropertyName, (float)obfMask);
                            if (obfMask != 0)
                            {
                                SanitizeClonedMaterialAliases(clone);
                            }
                        }

                        context.AssetSaver.SaveAsset(clone);
                        ObjectRegistry.RegisterReplacedObject(src, clone);
                        clonedBySource[src] = clone;
                        state.ClonedMaterials[src] = clone;
                        state.AllClonedMaterials.Add(clone);
                    }

                    patchedMats[i] = clone;
                }

                renderer.sharedMaterials = patchedMats;
            }
        }

        private static bool HasTextureSlot(Material mat, string prop)
        {
            return mat.HasProperty(prop) && mat.GetTexture(prop) != null;
        }

        private static bool IsFeatureOn(Material mat, string prop)
        {
            return mat.HasProperty(prop) && mat.GetFloat(prop) >= 0.5f;
        }

        private static int ApplyStaticMaterialObfuscation(Material mat, ShieldBuildContext state)
        {
            int mask = 0;
            var animProps = state.AnimatedMaterialProperties;

            // Bit 0 (1): _MainTex_ST affine obfuscation.
            // Skip if animated, scrolling/rotating, or if any vertex-stage / pre-OVERRIDE_MAIN consumer
            // (lilToon outline masks/vectors, normal map, parallax, AudioLink vertex, shadow masks using ddx/ddy)
            // reads _MainTex_ST before OVERRIDE_MAIN decrypts fd.uvMain.
            bool isOutlineShader = mat.shader != null &&
                mat.shader.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
            bool usesVertexOrPreMainUv = isOutlineShader
                || HasTextureSlot(mat, "_OutlineWidthMask")
                || HasTextureSlot(mat, "_OutlineVectorTex")
                || HasTextureSlot(mat, "_BumpMap")
                || (IsFeatureOn(mat, "_UseParallax") && HasTextureSlot(mat, "_ParallaxMap"))
                || (IsFeatureOn(mat, "_UseAudioLink") && IsFeatureOn(mat, "_AudioLink2Vertex"))
                || (IsFeatureOn(mat, "_UseShadow") && (
                    HasTextureSlot(mat, "_ShadowBorderMask") ||
                    HasTextureSlot(mat, "_ShadowBlurMask") ||
                    HasTextureSlot(mat, "_ShadowStrengthMask")));

            bool mainStSafe = !animProps.Contains("_MainTex_ST")
                && !animProps.Contains("_MainTex")
                && mat.HasProperty("_MainTex")
                && (!mat.HasProperty("_MainTex_ScrollRotate") || mat.GetVector("_MainTex_ScrollRotate") == Vector4.zero)
                && !usesVertexOrPreMainUv;

            if (mainStSafe)
            {
                Vector2 origScale = mat.GetTextureScale("_MainTex");
                Vector2 origOffset = mat.GetTextureOffset("_MainTex");
                var (kScale, kOffset) = XteaCipher.ComputeMainUvTransform(
                    state.XteaK0, state.XteaK1, state.XteaK2, state.XteaK3);
                mat.SetTextureScale("_MainTex", new Vector2(origScale.x * kScale.x, origScale.y * kScale.y));
                mat.SetTextureOffset("_MainTex", new Vector2(origOffset.x * kScale.x + kOffset.x, origOffset.y * kScale.y + kOffset.y));
                mask |= 1;
            }

            // Bit 1 (2) or Bit 2 (4): _Color reversible obfuscation (Linear/Gamma exact; HDR permute-only fallback)
            if (!animProps.Contains("_Color") && mat.HasProperty("_Color"))
            {
                Color origColor = mat.GetColor("_Color");
                bool isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Color obfColor = XteaCipher.ObfuscateColor(
                    origColor, isLinear, 1u,
                    state.XteaK0, state.XteaK1, state.XteaK2, state.XteaK3,
                    out bool usedFlip);
                mat.SetColor("_Color", obfColor);
                mask |= usedFlip ? 2 : 4;
            }

            return mask;
        }
    }
}
