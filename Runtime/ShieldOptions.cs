using System;
using UnityEngine;

namespace OpenAvatarShield.Runtime
{
    public enum ShieldMode
    {
        /// <summary>
        /// v0.2 Flagship: Dual-symmetric encryption. Random 56-bit key is saved ONLY in an external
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

        [Tooltip("Path to the encrypted local key vault relative to Unity project root (MUST be outside Assets/).")]
        public string vaultFilePath = "OpenAvatarShieldVault/vault.oas.json";

        [Tooltip("Optional passphrase for the local vault. Prefer entering via the Inspector password box (EditorPrefs); stripped in Resolving and NEVER written to .vrca.")]
        public string vaultPassphrase = "";

        [Tooltip("If enabled, unlocks locally ONLY in Unity Editor Play Mode (!isBuildingPlayer) for quick preview. Upload builds are ALWAYS locked (0.0).")]
        public bool allowPlayModeLocalUnlock = false;

        [Header("TBN Mesh Vertex Scrambling")]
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

        [Tooltip("Automatically adapt stock lilToon materials to OpenAvatarShield lilToon companion variants at NDMF build time (zero material property loss).")]
        public bool autoAdaptLilToon = true;

        [Tooltip("Automatically swap materials whose shaders lack OAS properties to the matching built-in OpenAvatarShield Toon shader.")]
        public bool autoSwapUnsupportedShaders = false;

        [Header("FX Animator Injection")]
        [Tooltip("Inject FX key driver layer and Expression Parameters automatically.")]
        public bool injectFxLayer = true;

        [Tooltip("OfflineLut mode only: base name of the synced 8-bit Int parameter when randomizeParameterNames is disabled.")]
        public string keyParameterName = "OAS_Key";

        [Tooltip("Append a short deterministic hash to injected parameter names to avoid collisions.")]
        public bool randomizeParameterNames = true;

        [Header("Exclusions")]
        [Tooltip("Optional list of Renderers to exclude from mesh scrambling and material patching.")]
        public Renderer[] excludedRenderers = Array.Empty<Renderer>();
    }
}
