using System;
using UnityEngine;

namespace OpenAvatarShield.Runtime
{
    /// <summary>
    /// Serializable build-time configuration for OpenAvatarShield.
    /// Consumed non-destructively by the NDMF build pipeline during avatar upload/play.
    /// </summary>
    [Serializable]
    public class ShieldOptions
    {
        [Tooltip("Enable or disable OpenAvatarShield during NDMF build.")]
        public bool enabled = true;

        [Header("Blueprint Binding (Build-Time Key Derivation)")]
        [Tooltip("Derive the 8-bit key and 256-entry shuffled mapping table from PipelineManager.blueprintId at build time.")]
        public bool bindBlueprintId = true;

        [Tooltip("Optional fallback or explicit blueprint ID override used if PipelineManager.blueprintId is empty.")]
        public string overrideBlueprintId = "";

        [Tooltip("Optional extra salt mixed into SHA-256 key derivation.")]
        public string customSalt = "";

        [Header("TBN Mesh Vertex Scrambling")]
        [Range(0.01f, 2.0f)]
        [Tooltip("Maximum local-space TBN displacement amplitude in meters for rigid vertices.")]
        public float scrambleAmplitude = 0.35f;

        [Range(0.0001f, 0.01f)]
        [Tooltip("Analytic worst-case LBS residual cap in meters at 90-degree joint bends (default 0.001m = 1mm).")]
        public float maxJointLbsError = 0.001f;

        [Tooltip("If enabled, only strictly single-bone rigid vertices (weight >= 0.999) are displaced.")]
        public bool rigidVerticesOnly = false;

        [Range(2, 7)]
        [Tooltip("Mesh UV channel used to store per-vertex decryption metadata (s1, amp, s2, active). Default UV3.")]
        public int metadataUvChannel = 3;

        [Tooltip("Also scramble static MeshFilter + MeshRenderer meshes on the avatar.")]
        public bool includeStaticMeshRenderers = true;

        [Tooltip("Automatically swap materials whose shaders lack _OasPermLUT to OpenAvatarShield/Toon during build.")]
        public bool autoSwapUnsupportedShaders = false;

        [Header("8-Bit Synced FX Key Driver (8 / 256 bits)")]
        [Tooltip("Inject 1 synced 8-bit Int parameter and 1 compact FX layer (Locked/Unlocked + 8-bit Direct BlendTree).")]
        public bool injectFxLayer = true;

        [Tooltip("Base name of the synced 8-bit Int parameter when randomizeParameterNames is disabled.")]
        public string keyParameterName = "OAS_Key";

        [Tooltip("Use a deterministic blueprint-derived hashed name (OAS_K_<hex8>) for the 8-bit key parameter and bit floats.")]
        public bool randomizeParameterNames = true;

        [Header("Exclusions")]
        [Tooltip("Optional list of Renderers to exclude from mesh scrambling and material patching.")]
        public Renderer[] excludedRenderers = Array.Empty<Renderer>();
    }
}
