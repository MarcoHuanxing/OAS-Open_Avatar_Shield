using System;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.Core;
#endif

[assembly: ExportsPlugin(typeof(OpenAvatarShield.Editor.AvatarShieldPlugin))]

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Top-level NDMF plugin entry for OpenAvatarShield.
    /// Runs non-destructively during BuildPhase.Optimizing after Modular Avatar, Avatar Optimizer,
    /// TexTransTool, and VRCFury so the final post-optimized meshes and FX controller are protected.
    /// </summary>
    internal sealed class AvatarShieldPlugin : Plugin<AvatarShieldPlugin>
    {
        public override string QualifiedName => "dev.open-avatar-shield.vrc";

        public override string DisplayName => "OpenAvatarShield";

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving)
                .Run("Snapshot OpenAvatarShield Config & Derive Blueprint Key", ctx =>
                {
                    var state = ctx.GetState<ShieldBuildContext>();
                    var config = ctx.AvatarRootObject.GetComponent<AvatarShieldConfig>();
                    if (config == null || config.options == null || !config.options.enabled)
                    {
                        state.Enabled = false;
                        return;
                    }

                    var src = config.options;
                    state.Options = new ShieldOptions
                    {
                        enabled = src.enabled,
                        bindBlueprintId = src.bindBlueprintId,
                        overrideBlueprintId = src.overrideBlueprintId,
                        customSalt = src.customSalt,
                        scrambleAmplitude = src.scrambleAmplitude,
                        maxJointLbsError = src.maxJointLbsError,
                        rigidVerticesOnly = src.rigidVerticesOnly,
                        metadataUvChannel = src.metadataUvChannel,
                        includeStaticMeshRenderers = src.includeStaticMeshRenderers,
                        autoSwapUnsupportedShaders = src.autoSwapUnsupportedShaders,
                        injectFxLayer = src.injectFxLayer,
                        keyParameterName = src.keyParameterName,
                        randomizeParameterNames = src.randomizeParameterNames,
                        excludedRenderers = src.excludedRenderers ?? Array.Empty<Renderer>()
                    };

                    if (state.Options.excludedRenderers != null)
                    {
                        foreach (var r in state.Options.excludedRenderers)
                        {
                            if (r != null)
                            {
                                state.ExcludedRenderers.Add(r);
                            }
                        }
                    }

                    state.EffectiveBlueprintId = ResolveBlueprintId(ctx.AvatarRootObject, state.Options);
                    state.Secrets = KeyDerivation.DeriveBuildSecrets(
                        state.EffectiveBlueprintId,
                        state.Options.customSalt);
                    state.LutTexture = KeyDerivation.CreatePermLutTexture(state.Secrets);
                    state.Enabled = true;

                    UnityEngine.Object.DestroyImmediate(config);
                });

            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("net.rs64.tex-trans-tool")
                .AfterPlugin("com.anatawa12.avatar-optimizer")
                .AfterPlugin("nadena.dev.modular-avatar")
                .AfterPlugin("com.vrcfury.vrcfury")
                .AfterPlugin("com.github.meshia")
                .AfterPlugin("jp.lilxyzw.ndmf-mesh-simplifier")
                .AfterPlugin("com.d4rkpl4y3r.avatar-optimizer")
                .Run(MeshScramblePass.Instance)
                .Then.Run(MaterialPatchPass.Instance)
                .Then.Run(AnimatorKeyPass.Instance)
                .Then.Run("Log OpenAvatarShield Build Summary", ctx =>
                {
                    var state = ctx.GetState<ShieldBuildContext>();
                    if (!state.Enabled)
                    {
                        return;
                    }

                    Debug.Log(
                        $"[OpenAvatarShield] Protected {state.ScrambledMeshCount} mesh(es) ({state.ScrambledVertexCount} vertices), " +
                        $"skipped {state.SkippedRendererCount} incompatible renderer(s) | " +
                        $"Blueprint='{state.EffectiveBlueprintId}', 8-bit Key={state.Secrets.TargetKey}, " +
                        $"Sync Cost={(state.Options.injectFxLayer && state.ProtectedRenderers.Count > 0 ? "8/256 bits" : "0/256 bits")}, CRTs=0.");
                });
        }

        internal static string ResolveBlueprintId(GameObject avatarRoot, ShieldOptions options)
        {
            if (options != null && !string.IsNullOrWhiteSpace(options.overrideBlueprintId))
            {
                return options.overrideBlueprintId.Trim();
            }

            if (options != null && options.bindBlueprintId && avatarRoot != null)
            {
#if OAS_VRCSDK3_AVATARS
                var pm = avatarRoot.GetComponent<PipelineManager>();
                if (pm != null && !string.IsNullOrWhiteSpace(pm.blueprintId))
                {
                    return pm.blueprintId.Trim();
                }
#endif
                Debug.LogWarning(
                    $"[OpenAvatarShield] PipelineManager.blueprintId is empty on '{avatarRoot.name}'. " +
                    "Falling back to avatar root name for build-time key derivation. Upload once or set overrideBlueprintId for stable blueprint binding.");
            }

            return avatarRoot != null ? avatarRoot.name : "OpenAvatarShield_Default";
        }
    }
}
