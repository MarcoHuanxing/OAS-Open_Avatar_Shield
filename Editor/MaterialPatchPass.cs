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
                if (renderer == null)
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
                        clone = Object.Instantiate(src);
                        clone.name = src.name + "_OAS";

                        if (!clone.HasProperty(requiredProp))
                        {
                            if (state.Options.autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(clone.shader))
                            {
                                Shader lilCompanion = LilToonAdapter.TryResolveCompanionShader(clone.shader, state.Mode);
                                if (lilCompanion != null)
                                {
                                    // Preserve 100% of lilToon's 700+ material properties losslessly!
                                    int savedQueue = clone.renderQueue;
                                    clone.shader = lilCompanion;
                                    clone.renderQueue = savedQueue;
                                }
                                else
                                {
                                    Debug.LogWarning(
                                        $"[OpenAvatarShield] Failed to resolve lilToon companion shader for '{clone.shader.name}'. " +
                                        "Run Tools > OpenAvatarShield > Generate lilToon Companion Shaders.");
                                }
                            }
                            else if (fallbackShader != null)
                            {
                                clone.shader = fallbackShader;
                            }
                        }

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
                                    // Always locked (0) in material; unlocked at runtime via OSC!
                                    clone.SetFloat(keyProp, 0f);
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
                                clone.SetFloat(MeshScramblePass.KeyPropertyName, 0f);
                            }
                        }

                        if (clone.HasProperty(MeshScramblePass.AmpScalePropertyName))
                        {
                            clone.SetFloat(MeshScramblePass.AmpScalePropertyName, 1.0f);
                        }

                        state.ClonedMaterials[src] = clone;
                    }

                    patchedMats[i] = clone;
                }

                renderer.sharedMaterials = patchedMats;
            }
        }
    }
}
