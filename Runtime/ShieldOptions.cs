using System;
using UnityEngine;

namespace OpenAvatarShield.Runtime
{
    public enum ShieldMode
    {
        /// <summary>
        /// v0.2/v0.3 Flagship: Dual-symmetric encryption. Random 56-bit key is saved ONLY in an external
        /// authenticated local vault (outside Assets/) and transmitted at runtime via VRChat OSC
        /// (8 synced Floats = 64/256 bits, 1 FX state, 0 transitions, 0 CRTs, 0 LUT textures).
        /// </summary>
        OscDualSymmetric = 0,

        /// <summary>
        /// v0.1 Compatible: Self-contained offline build with a 4 KB 256x1 shuffled mapping LUT
        /// and 1 synced 8-bit Int parameter (8/256 bits).
        /// </summary>
        OfflineLut = 1
    }

    public enum LockedPresentationMode
    {
        /// <summary>
        /// Show the TBN-shattered encrypted mesh while locked (0 extra sync bits).
        /// </summary>
        ShatteredMesh = 0,

        /// <summary>
        /// Hide real avatar renderers while locked and display a fallback stand-in object
        /// plus a world-space unlock progress bar driven by OSC (+8 sync bits for _OasProgress).
        /// </summary>
        FallbackAndProgressBar = 1
    }

    /// <summary>
    /// Serializable build-time configuration for OpenAvatarShield.
    /// Consumed non-destructively by the NDMF build pipeline during avatar upload/play.
    /// </summary>
    [Serializable]
    public class ShieldOptions
    {
        [Tooltip("Enable or disable OpenAvatarShield during NDMF build.")]
        public bool enabled = true;

        [Tooltip("Select Dual-Symmetric OSC XTEA mode (no key in .vrca) or Offline LUT mode (v0.1).")]
        public ShieldMode mode = ShieldMode.OscDualSymmetric;

        [Header("Locked-State Presentation (未解密展示形态)")]
        [Tooltip("Choose whether locked state shows the shattered mesh or swaps to a fallback model + unlock progress bar.")]
        public LockedPresentationMode lockedMode = LockedPresentationMode.ShatteredMesh;

        [Tooltip("Optional stand-in GameObject (Avatar child or Project Prefab/FBX) displayed while locked in FallbackAndProgressBar mode. Always excluded from mesh scrambling.")]
        public GameObject fallbackReplacementObject = null;

        [Tooltip("When lockedMode = FallbackAndProgressBar and fallbackReplacementObject is empty, automatically use VRChat SDK's default Robot (or a built-in procedural mini robot). Always excluded from mesh scrambling.")]
        public bool useDefaultVrcRobotFallback = true;

        [Tooltip("Automatically create a floating procedural progress bar quad above the avatar when lockedMode = FallbackAndProgressBar.")]
        public bool autoCreateProgressBar = true;

        [Tooltip("Optional custom Renderer with material._OasProgress to use instead of the auto-created progress bar quad.")]
        public Renderer customProgressBarRenderer = null;

        [Tooltip("Local offset (meters) of the auto-created progress bar relative to the Avatar root.")]
        public Vector3 progressBarLocalOffset = new Vector3(0f, 1.95f, 0f);

        [Tooltip("Width and height (meters) of the auto-created progress bar quad.")]
        public Vector2 progressBarSize = new Vector2(0.42f, 0.055f);

        [Header("Blueprint Binding")]
        [Tooltip("Bind build-time vault index / key derivation to PipelineManager.blueprintId.")]
        public bool bindBlueprintId = true;

        [Tooltip("Optional fallback or explicit blueprint ID override used if PipelineManager.blueprintId is empty.")]
        public string overrideBlueprintId = "";

        [Tooltip("Optional extra salt mixed into OfflineLut key derivation.")]
        public string customSalt = "";

        [Header("OSC Dual-Symmetric Vault (Mode = OscDualSymmetric)")]
        [Tooltip("OSC synced Float parameter prefix (8 parameters: <prefix>0 .. <prefix>7, 64/256 sync bits).")]
        public string oscParamPrefix = "OAS_K_";

        [Tooltip("Path to the encrypted local key vault (relative to Unity project root or absolute; unreferenced .json files are never packed into .vrca).")]
        public string vaultFilePath = "OpenAvatarShieldVault/vault.oas.json";

        [Tooltip("Optional passphrase for the local vault. Prefer entering via the Inspector password box (EditorPrefs); stripped in Resolving and NEVER written to .vrca.")]
        public string vaultPassphrase = "";

        [Tooltip("If enabled, unlocks locally ONLY in Unity Editor Play Mode (Application.isPlaying && !isBuildingPlayer) for quick preview. Upload builds are ALWAYS locked (0.0).")]
        public bool allowPlayModeLocalUnlock = false;

        [Header("TBN Mesh & 0-CRT Texture Encryption")]
        [Range(0.01f, 2.0f)]
        [Tooltip("Maximum local-space TBN displacement amplitude in meters for rigid vertices.")]
        public float scrambleAmplitude = 0.35f;

        [Range(0.0001f, 0.01f)]
        [Tooltip("Analytic worst-case LBS residual cap in meters at 90-degree joint bends (default 0.001m = 1mm).")]
        public float maxJointLbsError = 0.001f;

        [Tooltip("If enabled, only strictly single-bone rigid vertices (weight >= 0.9995) are displaced.")]
        public bool rigidVerticesOnly = false;

        [Range(2, 7)]
        [Tooltip("Mesh UV channel used to store per-vertex decryption metadata (nonce0, amp, nonce1, active). Default UV3.")]
        public int metadataUvChannel = 3;

        [Tooltip("Also scramble static MeshFilter + MeshRenderer meshes on the avatar.")]
        public bool includeStaticMeshRenderers = true;

        [Tooltip("0-CRT 16x16 Feistel tile shuffle + RGB channel permutation on _MainTex for shaders declaring _OasTexEncrypted (OscDualSymmetric mode).")]
        public bool encryptMainTextures = false;

        [Tooltip("Automatically adapt stock lilToon materials to OpenAvatarShield lilToon companion variants at NDMF build time (zero material property loss).")]
        public bool autoAdaptLilToon = true;

        [Tooltip("Automatically swap materials whose shaders lack OAS properties to the matching built-in OpenAvatarShield Toon shader.")]
        public bool autoSwapUnsupportedShaders = false;

        [Header("Meme String Obfuscator (整活模式：棍木混合替换)")]
        [Tooltip("Enable fun meme-string replacement on non-preserved BlendShapes, non-bone objects, and cloned asset names.")]
        public bool enableMemeNameObfuscation = false;

        [Tooltip("Comma-separated meme token pool mixed into unique obfuscated names (default: 棍,木,棍木,木棍).")]
        public string memeTokensCsv = "棍,木,棍木,木棍";

        [Range(4, 24)]
        [Tooltip("Number of meme tokens per generated obfuscated name.")]
        public int memeNameTokenLength = 10;

        [Tooltip("Preserve all canonical Japanese/English MMD BlendShapes (あ, い, まばたき, 笑い, ウィンク, etc.).")]
        public bool preserveMmdBlendShapes = true;

        [Tooltip("Preserve VRChat Descriptor Viseme/Eyelid BlendShapes and vrc.v_* / vrc.blink* / Basis names.")]
        public bool preserveBaseVisemeAndEyelidBlendShapes = true;

        [Tooltip("Keep the 'Body' GameObject name intact for MMD Dance World compatibility.")]
        public bool preserveMmdBodyObject = true;

        [Tooltip("Rename non-preserved custom BlendShapes and rewrite matching AnimationClip curves.")]
        public bool memeObfuscateBlendShapes = true;

        [Tooltip("Rename eligible non-Humanoid / non-Body child GameObjects and rewrite AnimationClip paths.")]
        public bool memeObfuscateNonBoneObjects = true;

        [Tooltip("Rename cloned Mesh, Material, AnimationClip, and AnimatorController asset names.")]
        public bool memeObfuscateAssetNames = true;

        [Header("FX Animator Injection")]
        [Tooltip("Inject FX key driver layer and Expression Parameters automatically.")]
        public bool injectFxLayer = true;

        [Tooltip("OfflineLut mode only: base name of the synced 8-bit Int parameter when randomizeParameterNames is disabled.")]
        public string keyParameterName = "OAS_Key";

        [Tooltip("Append a short deterministic hash to injected parameter names to avoid collisions (note: requires VRChat OSC Reset Config after re-upload).")]
        public bool randomizeParameterNames = false;

        [Header("Exclusions")]
        [Tooltip("Optional list of Renderers to exclude from mesh scrambling and material patching.")]
        public Renderer[] excludedRenderers = Array.Empty<Renderer>();
    }
}
