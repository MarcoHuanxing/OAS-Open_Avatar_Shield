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
                        // Use new Material(src) + detach Material Variant parent so Unity 2022 Material Variants
                        // become independent flattened materials and allow clone.shader = lilCompanion!
                        clone = new Material(src);
                        clone.name = src.name + "_OAS";
#if UNITY_2022_1_OR_NEWER
                        if (clone.isVariant || clone.parent != null)
                        {
                            clone.parent = null;
                        }
#endif

                        if (!clone.HasProperty(requiredProp))
                        {
                            if (state.Options.autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(clone.shader))
                            {
                                if (!LilToonAdapter.HasGeneratedCompanionShader(state.Mode))
                                {
                                    Debug.LogWarning(
                                        "[OpenAvatarShield] lilToon 附带着色器尚未生成或仍为旧版 V1（不支持 UsePass/ltspass_* 实机解密）。" +
                                        "请退出运行模式后，在 Inspector 里点击「生成 / 刷新 lilToon 附带着色器」升级到 V2！");
                                }

                                Shader lilCompanion = LilToonAdapter.TryResolveCompanionShader(clone.shader, state.Mode, allowGenerate: false);
                                if (lilCompanion != null)
                                {
                                    // Preserve 100% of lilToon's 700+ material properties losslessly!
                                    int savedQueue = src.renderQueue;
                                    clone.shader = lilCompanion;
                                    clone.renderQueue = savedQueue;

                                    if (!clone.HasProperty(requiredProp))
                                    {
                                        Debug.LogError(
                                            $"[OpenAvatarShield] 材质 '{src.name}' 切换着色器 '{lilCompanion.name}' 后仍缺少属性 '{requiredProp}'！" +
                                            $"（当前 shader='{clone.shader?.name}'）。请检查 Console 是否有 lilToon 附带着色器编译错误。");
                                    }
                                }
                                else
                                {
                                    Debug.LogWarning(
                                        $"[OpenAvatarShield] 未找到 '{clone.shader.name}' 对应的 lilToon 附带着色器。" +
                                        "请先在 Edit Mode 下点击 Inspector 里的「生成 / 刷新 lilToon 附带着色器」（或菜单 Tools > OpenAvatarShield）。");
                                }
                            }
                            else if (fallbackShader != null)
                            {
                                clone.shader = fallbackShader;
                            }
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
