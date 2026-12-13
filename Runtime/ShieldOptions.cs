using System;
using UnityEngine;

namespace OpenAvatarShield.Runtime
{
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
        [Tooltip("Bind build-time vault index to PipelineManager.blueprintId.")]
        public bool bindBlueprintId = true;

        [Tooltip("Optional fallback or explicit blueprint ID override used if PipelineManager.blueprintId is empty.")]
        public string overrideBlueprintId = "";

        [Header("OSC Dual-Symmetric Vault")]
        [Tooltip("OSC synced Float parameter prefix (8 parameters: <prefix>0 .. <prefix>7, 64/256 sync bits).")]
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

        [Tooltip("0-CRT 16x16 Feistel tile shuffle + RGB channel permutation on _MainTex for shaders declaring _OasTexEncrypted.")]
        public bool encryptMainTextures = false;

        [Tooltip("Automatically adapt stock lilToon materials to OpenAvatarShield lilToon companion variants at NDMF build time (zero material property loss).")]
        public bool autoAdaptLilToon = true;

        [Tooltip("Automatically swap materials whose shaders lack OAS properties to the built-in OpenAvatarShield Toon shader.")]
        public bool autoSwapUnsupportedShaders = false;

        [Header("FX Animator & Exclusions")]
        [Tooltip("Inject the minimal FX layer and Expression Parameters required for runtime OSC key injection.")]
        public bool injectFxLayer = true;

        [Tooltip("Append a per-build random hex suffix to OSC parameter names. Leave off to keep stable names OAS_K_0..7.")]
        public bool randomizeParameterNames = false;

        [Tooltip("Renderers explicitly excluded from mesh scrambling and material patching.")]
        public Renderer[] excludedRenderers = Array.Empty<Renderer>();
    }
}
