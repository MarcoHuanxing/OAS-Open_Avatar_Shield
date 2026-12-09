using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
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
                        if (!src.HasProperty(requiredProp))
                        {
                            if (state.Options.autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(src.shader))
                            {
                                if (!LilToonAdapter.HasGeneratedCompanionShader(state.Mode))
                                {
                                    Debug.LogWarning(
                                        "[OpenAvatarShield] lilToon 附带着色器尚未生成或仍为旧版 V1（不支持 UsePass/ltspass_* 实机解密）。" +
                                        "请退出运行模式后，在 Inspector 里点击「生成 / 刷新 lilToon 附带着色器」升级到 V2！");
                                }

                                Shader lilCompanion = LilToonAdapter.TryResolveCompanionShader(src.shader, state.Mode, allowGenerate: false);
                                if (lilCompanion != null)
                                {
                                    targetShader = lilCompanion;
                                }
                                else
                                {
                                    Debug.LogWarning(
                                        $"[OpenAvatarShield] 未找到 '{src.shader.name}' 对应的 lilToon 附带着色器。" +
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
                        clone = new Material(targetShader);
                        clone.CopyPropertiesFromMaterial(src);
                        clone.name = src.name + "_OAS";
                        clone.renderQueue = src.renderQueue;
                        clone.enableInstancing = src.enableInstancing;
                        clone.doubleSidedGI = src.doubleSidedGI;
                        clone.globalIlluminationFlags = src.globalIlluminationFlags;

                        if (targetShader != src.shader && !clone.HasProperty(requiredProp))
                        {
                            Debug.LogError(
                                $"[OpenAvatarShield] 材质 '{src.name}' 使用着色器 '{targetShader.name}' 创建后仍缺少属性 '{requiredProp}'！" +
                                $"（当前 shader='{clone.shader?.name}'）。请检查 Console 是否有 lilToon 附带着色器编译错误。");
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
