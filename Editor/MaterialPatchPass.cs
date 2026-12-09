using nadena.dev.ndmf;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones materials on protected renderers and binds _OasPermLUT, _OasKey=0 (locked default),
    /// and _OasAmplitudeScale=1.0 without mutating original project materials.
    /// </summary>
    internal sealed class MaterialPatchPass : Pass<MaterialPatchPass>
    {
        private const string FallbackShaderName = "OpenAvatarShield/Toon";

        public override string DisplayName => "OpenAvatarShield: Bind Shuffled LUT & Lock Materials";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.ProtectedRenderers.Count == 0 || state.LutTexture == null)
            {
                return;
            }

            Shader fallbackShader = state.Options.autoSwapUnsupportedShaders
                ? Shader.Find(FallbackShaderName)
                : null;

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

                        if (!clone.HasProperty(MeshScramblePass.LutPropertyName) && fallbackShader != null)
                        {
                            clone.shader = fallbackShader;
                        }

                        if (clone.HasProperty(MeshScramblePass.LutPropertyName))
                        {
                            clone.SetTexture(MeshScramblePass.LutPropertyName, state.LutTexture);
                        }
                        if (clone.HasProperty(MeshScramblePass.KeyPropertyName))
                        {
                            // Locked by default (0); unlocked at runtime by the 8-bit FX Animator layer.
                            clone.SetFloat(MeshScramblePass.KeyPropertyName, 0f);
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
