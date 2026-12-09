using System.Collections.Generic;
using OpenAvatarShield.Runtime;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Shared per-build state passed across OpenAvatarShield NDMF passes.
    /// In OscDualSymmetric mode, OscKeyLimbs lives ONLY in memory during the Editor build,
    /// is written ONLY to the external encrypted vault outside Assets/, and is NEVER serialized into .vrca.
    /// </summary>
    internal sealed class ShieldBuildContext
    {
        public bool Enabled { get; set; }
        public bool IsPlayMode { get; set; }
        public ShieldMode Mode { get; set; } = ShieldMode.OscDualSymmetric;
        public ShieldOptions Options { get; set; }
        public string EffectiveBlueprintId { get; set; }

        // Mode = OfflineLut (v0.1)
        public ShieldSecrets Secrets { get; set; }
        public Texture2D LutTexture { get; set; }
        public string ResolvedKeyParamName { get; set; }
        public string[] ResolvedBitParamNames { get; set; }

        // Mode = OscDualSymmetric (v0.2/v0.3)
        public byte[] OscKeyLimbs { get; set; }       // 8 x 7-bit limbs [0..127] — NEVER serialized into .vrca!
        public uint OscSaltLo { get; set; }           // Public 24-bit salt
        public uint OscSaltHi { get; set; }           // Public 24-bit salt
        public uint XteaK0 { get; set; }
        public uint XteaK1 { get; set; }
        public uint XteaK2 { get; set; }
        public uint XteaK3 { get; set; }
        public string ResolvedOscParamPrefix { get; set; }
        public string VaultSavedPath { get; set; }
        public GameObject ActiveFallbackObject { get; set; }
        public GameObject AutoCreatedProgressBarObject { get; set; }

        public HashSet<Renderer> ExcludedRenderers { get; } = new HashSet<Renderer>();
        public HashSet<Renderer> ProtectedRenderers { get; } = new HashSet<Renderer>();
        public Dictionary<Material, Material> ClonedMaterials { get; } = new Dictionary<Material, Material>();

        public bool IsExcludedRenderer(Renderer renderer)
        {
            if (renderer == null)
            {
                return true;
            }
            if (ExcludedRenderers.Contains(renderer))
            {
                return true;
            }
            Transform tf = renderer.transform;
            if (ActiveFallbackObject != null && tf.IsChildOf(ActiveFallbackObject.transform))
            {
                return true;
            }
            if (Options != null && Options.fallbackReplacementObject != null &&
                Options.fallbackReplacementObject.scene.IsValid() &&
                tf.IsChildOf(Options.fallbackReplacementObject.transform))
            {
                return true;
            }
            if (AutoCreatedProgressBarObject != null && tf.IsChildOf(AutoCreatedProgressBarObject.transform))
            {
                return true;
            }
            if (Options != null && Options.customProgressBarRenderer != null &&
                tf.IsChildOf(Options.customProgressBarRenderer.transform))
            {
                return true;
            }
            return false;
        }

        public int ScrambledMeshCount { get; set; }
        public int ScrambledVertexCount { get; set; }
        public int EncryptedTextureCount { get; set; }
        public int MemeRenamedBlendShapes { get; set; }
        public int MemeRenamedObjects { get; set; }
        public int SkippedRendererCount { get; set; }
    }
}
