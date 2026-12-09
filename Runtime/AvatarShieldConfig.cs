using UnityEngine;

namespace OpenAvatarShield.Runtime
{
    /// <summary>
    /// Attach this component to the root GameObject of a VRChat Avatar (alongside VRCAvatarDescriptor).
    /// Marked IEditorOnly and stripped automatically during NDMF Resolving, leaving zero custom
    /// MonoBehaviours in the uploaded AssetBundle.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("OpenAvatarShield/Avatar Shield Config")]
    public sealed class AvatarShieldConfig : MonoBehaviour
#if OAS_VRCSDK3_AVATARS
        , VRC.SDKBase.IEditorOnly
#endif
    {
        [SerializeField]
        public ShieldOptions options = new ShieldOptions();
    }
}
