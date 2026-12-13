using System;
using UnityEngine;

namespace OpenAvatarShield.Runtime
{
    public enum OscSyncProtocolMode
    {
        /// <summary>
        /// Direct 8 synced Floats (64/256 bits, instant unlock, 1-state FX pass-through).
        /// </summary>
        Sync64Direct = 0,

        /// <summary>
        /// 4-frame Time-Division Multiplexing over 20/256 bits (2 Floats + 4 Bools) with
        /// 0-CRT Mecanim AAP local memory latch (~2s unlock + background late-joiner carousel).
        /// </summary>
        Async20Tdm = 1
    }

    public enum LockedPresentationMode
    {
        /// <summary>
        /// Show the TBN-shattered encrypted mesh while locked (0 extra sync bits).
        /// </summary>
        ShatteredMesh = 0,

        /// <summary>
        /// Hide real avatar renderers while locked and display a fallback stand-in object
        /// plus a world-space unlock progress bar driven by a 1-bit Bool internal animation clip (+1 sync bit).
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

        [Header("Locked-State Presentation (未解密展示形态)")]
        [Tooltip("Choose whether locked state shows the shattered mesh or swaps to a fallback model + unlock progress bar.")]
        public LockedPresentationMode lockedMode = LockedPresentationMode.ShatteredMesh;

        [Tooltip("Optional stand-in GameObject (Avatar child or Project Prefab/FBX) displayed while locked in FallbackAndProgressBar mode. Always excluded from mesh scrambling.")]
        public GameObject fallbackReplacementObject = null;

        [Tooltip("When lockedMode = FallbackAndProgressBar and fallbackReplacementObject is empty, automatically use VRChat SDK's default Robot (or a built-in procedural mini robot). Always excluded from mesh scrambling.")]
        public bool useDefaultVrcRobotFallback = true;

        [Tooltip("Automatically merge rigged fallback model bones (e.g. VRC default Robot or Humanoid prefab) using Modular Avatar Merge Armature (or built-in Humanoid merger if MA is not installed).")]
        public bool autoMergeFallbackArmature = true;

        [Tooltip("Automatically create a floating procedural progress bar quad above the avatar when lockedMode = FallbackAndProgressBar.")]
        public bool autoCreateProgressBar = true;

        [Tooltip("Optional custom Renderer with material._OasProgress to use instead of the auto-created progress bar quad.")]
        public Renderer customProgressBarRenderer = null;

        [Range(0.15f, 3.0f)]
        [Tooltip("Duration in seconds for the internal unlock progress bar animation clip (triggered by a 1-bit Bool).")]
        public float progressBarDuration = 0.6f;

        [Tooltip("Local offset (meters) of the auto-created progress bar relative to the Avatar root.")]
        public Vector3 progressBarLocalOffset = new Vector3(0f, 1.95f, 0f);

        [Tooltip("Width and height (meters) of the auto-created progress bar quad.")]
        public Vector2 progressBarSize = new Vector2(0.42f, 0.055f);

        [Header("Blueprint Binding")]
        [Tooltip("Bind build-time vault index to PipelineManager.blueprintId.")]
        public bool bindBlueprintId = true;

        [Tooltip("Cryptographically mix the official avtr_ blueprintId into 56-bit key derivation (HMAC-SHA256), 48-bit public salt, and per-mesh vertex nonces to prevent cross-avatar key reuse leaks.")]
        public bool bindBlueprintSalt = true;

        [Tooltip("During real uploads when PipelineManager.blueprintId has no official avtr_ ID yet, automatically turn the 1st upload into a tiny empty placeholder shell so VRChat assigns an avtr_ ID without uploading real assets.")]
        public bool autoEmptyShellPreUpload = true;

        [Tooltip("Optional fallback or explicit blueprint ID override used if PipelineManager.blueprintId is empty.")]
        public string overrideBlueprintId = "";

        [Header("Local Key Vault & OSC Unlock")]
        [Tooltip("Choose 64-bit instant sync (8 Floats) or 20-bit 4-frame TDM async sync (2 Floats + 4 Bools, saves 44 sync bits).")]
        public OscSyncProtocolMode syncProtocolMode = OscSyncProtocolMode.Async20Tdm;

        [Tooltip("OSC synced parameter prefix (Sync64: <prefix>0..7; Async20: <prefix>D0/D1/G0/G1/WE/En).")]
        public string oscParamPrefix = "OAS_K_";

        [Tooltip("Path to the encrypted local key vault (relative to Unity project root or absolute; unreferenced .json files are never packed into .vrca).")]
        public string vaultFilePath = "OpenAvatarShieldVault/vault.oas.json";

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

        [Tooltip("0-CRT 16x16 Feistel tile shuffle + RGB channel permutation on main texture for shaders declaring _OasTexEncrypted (lilToon companion & built-in Toon).")]
        public bool encryptMainTextures = false;

        [Tooltip("When encrypting textures on shaders declaring _OasMainTex, place the encrypted texture in _OasMainTex and assign a tiny 16x16 decoy texture to stock _MainTex to prevent direct revert to stock lilToon.")]
        public bool isolateMainTexSlot = true;

        [Tooltip("Compress 64-multiple encrypted textures with DXT5 (4x4 blocks align with 16x16 Feistel tiles) to prevent 4x VRAM bloat.")]
        public bool compressEncryptedTextures = true;

        [Tooltip("Reversibly encrypt mesh UV0 per-vertex using the 56-bit OSC key; reverting to stock shaders shreds UV mapping.")]
        public bool encryptMeshUv0 = false;

        [Tooltip("Reversibly obfuscate static (un-animated) material parameters (_Color, _MainTex_ST) using the 56-bit OSC key to defeat direct revert to stock lilToon.")]
        public bool obfuscateMaterialParams = false;

        [Tooltip("Automatically adapt stock lilToon materials to OpenAvatarShield lilToon companion variants at NDMF build time (zero material property loss).")]
        public bool autoAdaptLilToon = true;

        [Tooltip("Automatically swap materials whose shaders lack OAS properties to the built-in OpenAvatarShield Toon shader.")]
        public bool autoSwapUnsupportedShaders = false;

        [Header("Meme Name Obfuscation (棍木整活混淆)")]
        [Tooltip("Replace non-preserved BlendShapes, non-bone GameObjects, Animator layers/states/BlendTrees, local non-synced parameters, and cloned asset names with mixed meme strings.")]
        public bool enableMemeNameObfuscation = false;

        [Tooltip("Skip meme name obfuscation during Unity Play Mode so Hierarchy/Inspector stay readable while testing (still runs automatically on real VRChat uploads).")]
        public bool memeSkipInPlayMode = true;

        [Tooltip("Comma-separated tokens used to generate unique meme names.")]
        public string memeTokensCsv = "棍,木,棍木,木棍";

        [Range(4, 24)]
        [Tooltip("Number of tokens concatenated per generated meme name.")]
        public int memeNameTokenLength = 8;

        [Tooltip("Obfuscate non-whitelisted BlendShape names and remap AnimationClip blendShape curves.")]
        public bool memeObfuscateBlendShapes = true;

        [Tooltip("Preserve the 148 standard MMD dance BlendShape names.")]
        public bool preserveMmdBlendShapes = true;

        [Tooltip("Preserve VRChat Base Viseme (vrc.v_*) and Eyelid BlendShape names.")]
        public bool preserveBaseVisemeAndEyelidBlendShapes = true;

        [Tooltip("Obfuscate non-bone GameObject names (preserving Humanoid bones, SkinnedMeshRenderer bones, PhysBone roots, and AvatarMask paths) and remap AnimationClip paths.")]
        public bool memeObfuscateNonBoneObjects = true;

        [Tooltip("Preserve the GameObject named 'Body' for MMD dance world compatibility.")]
        public bool preserveMmdBodyObject = true;

        [Tooltip("Obfuscate cloned Mesh, Material, Texture, AnimationClip, AnimatorController, and ExpressionParameters asset names.")]
        public bool memeObfuscateAssetNames = true;

        [Tooltip("Obfuscate Animator Layer, StateMachine, State, and BlendTree names across all Playable Layers.")]
        public bool memeObfuscateAnimatorInternals = true;

        [Tooltip("Obfuscate local non-synced Animator parameters (strictly preserving ExpressionParameters, ExpressionsMenu, VRChat built-in, PhysBone/Contact, and OAS_* parameters).")]
        public bool memeObfuscateLocalParameters = true;

        [Header("FX Animator & Exclusions")]
        [Tooltip("Inject the minimal FX layer and Expression Parameters required for runtime OSC key injection.")]
        public bool injectFxLayer = true;

        [Tooltip("Append a per-build random hex suffix to OSC parameter names. Leave off to keep stable names OAS_K_0..7.")]
        public bool randomizeParameterNames = false;

        [Tooltip("Renderers explicitly excluded from mesh scrambling and material patching.")]
        public Renderer[] excludedRenderers = Array.Empty<Renderer>();
    }
}
