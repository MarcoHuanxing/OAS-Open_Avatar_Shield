using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones materials on protected renderers and binds mode-specific shader properties
    /// (locked at 0 by default) without mutating original project materials.
    /// </summary>
    internal sealed class MaterialPatchPass : Pass<MaterialPatchPass>
    {
        private const string FallbackOfflineShaderName = "OpenAvatarShield/Toon";
        private const string FallbackOscShaderName = "OpenAvatarShield/Toon (OSC XTEA)";

        public override string DisplayName => "OpenAvatarShield: Bind Shader Parameters & Lock Materials";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.ProtectedRenderers.Count == 0)
            {
                return;
            }
            if (state.Mode == ShieldMode.OfflineLut && state.LutTexture == null)
            {
                return;
            }

            string fallbackName = state.Mode == ShieldMode.OscDualSymmetric
                ? FallbackOscShaderName
                : FallbackOfflineShaderName;

            Shader fallbackShader = state.Options.autoSwapUnsupportedShaders
                ? Shader.Find(fallbackName)
                : null;

            string requiredProp = MeshScramblePass.GetRequiredPropertyName(state.Mode);
            bool loggedStaleLilToonError = false;
            bool loggedFirstPatchedSample = false;

            if (state.IsPlayMode && !state.Options.allowPlayModeLocalUnlock)
            {
                Debug.LogWarning(
                    "[OpenAvatarShield] 当前未勾选「允许 Play Mode 本地预览解锁」，材质密钥已按锁定态写入 0（Play Mode 下网格保持破碎属正常加密效果）。" +
                    "如需在 Play Mode 本地预览解锁后的平滑模型，请勾选「允许 Play Mode 本地预览解锁」后重进 Play Mode。");
            }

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

                    if (!state.ClonedMaterials.TryGetValue(src, out Material clone))
                    {
                        Shader targetShader = src.shader;
                        Material template = null;
                        if (!src.HasProperty(requiredProp))
                        {
                            if (state.Options.autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(src.shader))
                            {
                                if (!loggedStaleLilToonError && !LilToonAdapter.HasGeneratedCompanionShader(state.Mode))
                                {
                                    loggedStaleLilToonError = true;
                                    string health = LilToonAdapter.GetCompanionHealthSummary(state.Mode);
                                    Debug.LogError(
                                        $"[OpenAvatarShield] lilToon V5 附带着色器未就绪（{health}）。" +
                                        "请先退出运行模式，在 AvatarShieldConfig 上点击「生成 / 刷新 lilToon 附带着色器」，确认 Console 打印「编译错误=0, 缺属性=0」后再进入 Play Mode！");
                                }

                                // Preferred: pre-generated OAS material asset (auto-created on demand if missing).
                                template = OasMaterialLibrary.GetOrCreate(src, state.Mode, false, out string genErr);
                                if (template == null && !string.IsNullOrEmpty(genErr))
                                {
                                    Debug.LogError($"[OpenAvatarShield] 材质 '{src.name}' 的加密材质不可用：{genErr}");
                                }

                                Shader lilCompanion = template != null
                                    ? template.shader
                                    : LilToonAdapter.TryResolveCompanionShader(src.shader, state.Mode, allowGenerate: false);
                                if (lilCompanion != null)
                                {
                                    targetShader = lilCompanion;
                                }
                                else
                                {
                                    Debug.LogError(
                                        $"[OpenAvatarShield] 未找到 '{src.shader.name}' 对应的 lilToon V5 附带着色器。" +
                                        "请先在 Edit Mode 下点击 Inspector 里的「生成 / 刷新 lilToon 附带着色器」（或菜单 Tools > OpenAvatarShield）。");
                                }
                            }
                            else if (fallbackShader != null)
                            {
                                targetShader = fallbackShader;
                            }
                        }

                        // Construct a standalone non-variant Material directly from targetShader and copy all
                        // resolved (inherited + overridden) properties from src — never mutates shader on a Variant!
                        clone = template != null ? new Material(template) : new Material(targetShader);
                        if (template != null && !EditorUtility.IsPersistent(template))
                        {
                            UnityEngine.Object.DestroyImmediate(template);
                            template = null;
                        }
                        bool hasPropBeforeCopy = clone.HasProperty(requiredProp);
                        if (targetShader != src.shader)
                        {
                            // NOT CopyPropertiesFromMaterial: it overwrites the property sheet and drops _Oas* props.
                            OasMaterialLibrary.CopyCommonProperties(clone, src);
                        }
                        else
                        {
                            clone.CopyPropertiesFromMaterial(src);
                        }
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

                        // Raw Unity Play Mode does not execute VRCAvatarDescriptor FX unless Gesture Manager runs.
                        // When allowPlayModeLocalUnlock is checked during Play Mode (NEVER during VRCSDK Edit-Mode upload),
                        // bind the ephemeral Play Mode key directly so preview decrypts immediately!
                        bool playModeDirectUnlock = state.IsPlayMode && state.Options.allowPlayModeLocalUnlock;

                        if (state.Mode == ShieldMode.OscDualSymmetric)
                        {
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
                                    // ALWAYS 0 in upload builds; ephemeral Play Mode key only when Play Mode preview is enabled!
                                    clone.SetFloat(keyProp, playModeDirectUnlock ? (float)state.OscKeyLimbs[b] : 0f);
                                }
                            }
                        }
                        else
                        {
                            if (clone.HasProperty(MeshScramblePass.LutPropertyName))
                            {
                                clone.SetTexture(MeshScramblePass.LutPropertyName, state.LutTexture);
                            }
                            if (clone.HasProperty(MeshScramblePass.KeyPropertyName))
                            {
                                clone.SetFloat(MeshScramblePass.KeyPropertyName, playModeDirectUnlock ? (float)state.Secrets.TargetKey : 0f);
                            }
                        }

                        if (clone.HasProperty(MeshScramblePass.AmpScalePropertyName))
                        {
                            clone.SetFloat(MeshScramblePass.AmpScalePropertyName, 1.0f);
                        }

                        if (!loggedFirstPatchedSample)
                        {
                            loggedFirstPatchedSample = true;
                            string shPath = clone.shader != null ? AssetDatabase.GetAssetPath(clone.shader) : "null";
                            if (state.Mode == ShieldMode.OscDualSymmetric)
                            {
                                float[] gotKeys = new float[8];
                                for (int b = 0; b < 8; b++)
                                {
                                    string kp = MeshScramblePass.KeyPropertyName + b;
                                    gotKeys[b] = clone.HasProperty(kp) ? clone.GetFloat(kp) : -1f;
                                }
                                float gotSaltLo = clone.HasProperty(MeshScramblePass.OscSaltLoPropertyName)
                                    ? clone.GetFloat(MeshScramblePass.OscSaltLoPropertyName) : -1f;
                                float gotSaltHi = clone.HasProperty(MeshScramblePass.OscSaltHiPropertyName)
                                    ? clone.GetFloat(MeshScramblePass.OscSaltHiPropertyName) : -1f;
                                float gotAmp = clone.HasProperty(MeshScramblePass.AmpScalePropertyName)
                                    ? clone.GetFloat(MeshScramblePass.AmpScalePropertyName) : -1f;
                                string gotKeyStr = string.Join(",", gotKeys);
                                string expKeyStr = string.Join(",", state.OscKeyLimbs);
                                Debug.Log(
                                    $"[OpenAvatarShield] 首材质诊断 mat='{clone.name}', shader='{clone.shader?.name}' ('{shPath}'), " +
                                    $"playModeDirectUnlock={playModeDirectUnlock} (IsPlayMode={state.IsPlayMode}, allowPlayModeLocalUnlock={state.Options.allowPlayModeLocalUnlock}), " +
                                    $"Keys=[{gotKeyStr}] (expected=[{expKeyStr}]), Salt=({gotSaltLo},{gotSaltHi}), AmpScale={gotAmp}");
                            }
                            else
                            {
                                float gotKey = clone.HasProperty(MeshScramblePass.KeyPropertyName)
                                    ? clone.GetFloat(MeshScramblePass.KeyPropertyName) : -1f;
                                float gotAmp = clone.HasProperty(MeshScramblePass.AmpScalePropertyName)
                                    ? clone.GetFloat(MeshScramblePass.AmpScalePropertyName) : -1f;
                                Debug.Log(
                                    $"[OpenAvatarShield] 首材质诊断 mat='{clone.name}', shader='{clone.shader?.name}' ('{shPath}'), " +
                                    $"playModeDirectUnlock={playModeDirectUnlock} (IsPlayMode={state.IsPlayMode}, allowPlayModeLocalUnlock={state.Options.allowPlayModeLocalUnlock}), " +
                                    $"Key={gotKey} (expected={state.Secrets.TargetKey}), AmpScale={gotAmp}");
                            }
                        }

                        context.AssetSaver.SaveAsset(clone);
                        ObjectRegistry.RegisterReplacedObject(src, clone);
                        state.ClonedMaterials[src] = clone;
                    }

                    patchedMats[i] = clone;
                }

                renderer.sharedMaterials = patchedMats;
            }
        }
    }
}
