using nadena.dev.ndmf;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Instantiates/prepares the fallback stand-in model in BuildPhase.Transforming BEFORE
    /// Modular Avatar runs so rigged fallback models (such as VRChat's default Robot or full
    /// Humanoid prefabs) can attach ModularAvatarMergeArmature and track body movement naturally.
    /// Skips automatically during Empty-Shell Pre-Upload.
    /// </summary>
    internal sealed class FallbackPreparePass : Pass<FallbackPreparePass>
    {
        public override string DisplayName => "OpenAvatarShield: Prepare Fallback Model & Merge Armature";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.IsEmptyShellPreUpload || state.Options == null)
            {
                return;
            }

            FallbackRobotBuilder.PrepareFallbackObject(context, state);
        }
    }
}
