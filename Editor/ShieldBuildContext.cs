using System.Collections.Generic;
using OpenAvatarShield.Runtime;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Shared per-build state passed across OpenAvatarShield NDMF passes.
    /// </summary>
    internal sealed class ShieldBuildContext
    {
        public bool Enabled { get; set; }
        public ShieldOptions Options { get; set; }
        public string EffectiveBlueprintId { get; set; }
        public ShieldSecrets Secrets { get; set; }
        public Texture2D LutTexture { get; set; }
        public string ResolvedKeyParamName { get; set; }
        public string[] ResolvedBitParamNames { get; set; }

        public HashSet<Renderer> ExcludedRenderers { get; } = new HashSet<Renderer>();
        public HashSet<Renderer> ProtectedRenderers { get; } = new HashSet<Renderer>();
        public Dictionary<Material, Material> ClonedMaterials { get; } = new Dictionary<Material, Material>();

        public int ScrambledMeshCount { get; set; }
        public int ScrambledVertexCount { get; set; }
        public int SkippedRendererCount { get; set; }
    }
}
