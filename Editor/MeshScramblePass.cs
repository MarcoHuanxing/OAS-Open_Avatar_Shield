using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones meshes on compatible renderers and applies LBS-safe TBN local-space vertex scrambling
    /// using the blueprint-bound 256-entry shuffled mapping table LUT.
    /// </summary>
    internal sealed class MeshScramblePass : Pass<MeshScramblePass>
    {
        public const string LutPropertyName = "_OasPermLUT";
        public const string KeyPropertyName = "_OasKey";
        public const string AmpScalePropertyName = "_OasAmplitudeScale";

        public override string DisplayName => "OpenAvatarShield: TBN Mesh Vertex Scramble";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null || state.Secrets == null)
            {
                return;
            }

            var options = state.Options;
            var secrets = state.Secrets;
            int uvChannel = Mathf.Clamp(options.metadataUvChannel, 2, 7);

            // 1. SkinnedMeshRenderers
            var smrs = context.AvatarRootObject.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            foreach (var smr in smrs)
            {
                if (smr == null || smr.sharedMesh == null || state.ExcludedRenderers.Contains(smr))
                {
                    continue;
                }

                if (!IsRendererSupported(smr, options.autoSwapUnsupportedShaders))
                {
                    state.SkippedRendererCount++;
                    Debug.LogWarning(
                        $"[OpenAvatarShield] Skipping SkinnedMeshRenderer '{smr.name}': none of its materials declare '{LutPropertyName}'. " +
                        "Include OpenAvatarShield.hlsl in your shader or enable 'autoSwapUnsupportedShaders'.");
                    continue;
                }

                Mesh cloned = ScrambleMesh(
                    smr.sharedMesh,
                    isSkinned: true,
                    meshKey: smr.name + "|" + smr.sharedMesh.name,
                    options: options,
                    secrets: secrets,
                    uvChannel: uvChannel,
                    out int displacedCount);

                smr.sharedMesh = cloned;
                smr.localBounds = ExpandBounds(smr.localBounds, options.scrambleAmplitude * 2.5f);
                state.ProtectedRenderers.Add(smr);
                state.ScrambledMeshCount++;
                state.ScrambledVertexCount += displacedCount;
            }

            // 2. Static MeshRenderers (optional)
            if (options.includeStaticMeshRenderers)
            {
                var mrs = context.AvatarRootObject.GetComponentsInChildren<MeshRenderer>(includeInactive: true);
                foreach (var mr in mrs)
                {
                    if (mr == null || state.ExcludedRenderers.Contains(mr))
                    {
                        continue;
                    }

                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null)
                    {
                        continue;
                    }

                    if (!IsRendererSupported(mr, options.autoSwapUnsupportedShaders))
                    {
                        state.SkippedRendererCount++;
                        Debug.LogWarning(
                            $"[OpenAvatarShield] Skipping MeshRenderer '{mr.name}': none of its materials declare '{LutPropertyName}'.");
                        continue;
                    }

                    Mesh cloned = ScrambleMesh(
                        mf.sharedMesh,
                        isSkinned: false,
                        meshKey: mr.name + "|" + mf.sharedMesh.name,
                        options: options,
                        secrets: secrets,
                        uvChannel: uvChannel,
                        out int displacedCount);

                    mf.sharedMesh = cloned;
                    state.ProtectedRenderers.Add(mr);
                    state.ScrambledMeshCount++;
                    state.ScrambledVertexCount += displacedCount;
                }
            }
        }

        internal static bool IsRendererSupported(Renderer renderer, bool autoSwapUnsupported)
        {
            if (autoSwapUnsupported)
            {
                return true;
            }

            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] != null && mats[i].HasProperty(LutPropertyName))
                {
                    return true;
                }
            }
            return false;
        }

        private static Mesh ScrambleMesh(
            Mesh srcMesh,
            bool isSkinned,
            string meshKey,
            ShieldOptions options,
            ShieldSecrets secrets,
            int uvChannel,
            out int displacedCount)
        {
            Mesh mesh = Object.Instantiate(srcMesh);
            mesh.name = srcMesh.name + "_OAS";

            int vertCount = mesh.vertexCount;
            if (vertCount == 0)
            {
                displacedCount = 0;
                return mesh;
            }

            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            if (normals == null || normals.Length != vertCount)
            {
                mesh.RecalculateNormals();
                normals = mesh.normals;
            }

            Vector4[] tangents = mesh.tangents;
            if (tangents == null || tangents.Length != vertCount)
            {
                mesh.RecalculateTangents();
                tangents = mesh.tangents;
            }

            BoneWeight[] boneWeights = isSkinned ? mesh.boneWeights : null;
            bool hasWeights = boneWeights != null && boneWeights.Length == vertCount;

            // Detect vertices whose BlendShapes mutate normals or tangents; keep amp=0 on those
            // so facial expressions / visemes never suffer TBN basis mismatch.
            bool[] hasBsNormalOrTangentDelta = DetectBlendShapeNormalDeltas(mesh, vertCount);

            uint meshSalt = KeyDerivation.Fnv1a32(meshKey);
            int targetKey = secrets.TargetKey;
            int[] perm = secrets.Perm;
            Vector3[] lut = secrets.LutOffsets;

            var uvMeta = new List<Vector4>(vertCount);
            displacedCount = 0;

            for (int i = 0; i < vertCount; i++)
            {
                Vector3 rawN = normals[i];
                float nLenSq = rawN.sqrMagnitude;
                if (nLenSq < 1e-10f || hasBsNormalOrTangentDelta[i])
                {
                    uvMeta.Add(new Vector4(0f, 0f, 0f, 1f));
                    continue;
                }

                Vector3 N = rawN / Mathf.Sqrt(nLenSq);
                Vector4 rawT = tangents[i];
                Vector3 tRawXyz = new Vector3(rawT.x, rawT.y, rawT.z);
                Vector3 tProj = tRawXyz - N * Vector3.Dot(tRawXyz, N);
                float tLenSq = tProj.sqrMagnitude;
                if (tLenSq < 1e-10f)
                {
                    uvMeta.Add(new Vector4(0f, 0f, 0f, 1f));
                    continue;
                }

                Vector3 T = tProj / Mathf.Sqrt(tLenSq);
                float handedness = rawT.w < 0f ? -1f : 1f;
                Vector3 B = Vector3.Cross(N, T) * handedness;

                float amp = ComputeVertexAmplitude(isSkinned, hasWeights, boneWeights, i, options);
                if (amp <= 1e-6f)
                {
                    uvMeta.Add(new Vector4(0f, 0f, 0f, 1f));
                    continue;
                }

                var (s1, s2) = KeyDerivation.ComputeVertexSlots(i, meshSalt, perm);

                // Exact same wrap arithmetic as OasWrap256() in OpenAvatarShield.hlsl
                int idx1 = s1 + targetKey;
                if (idx1 >= 256) idx1 -= 256;
                int idx2 = s2 + (255 - targetKey);
                if (idx2 >= 256) idx2 -= 256;

                Vector3 d1 = lut[idx1];
                Vector3 d2 = lut[idx2];
                Vector3 delta = ((d1 + d2) * 0.5f) * amp;

                vertices[i] += N * delta.x + T * delta.y + B * delta.z;
                uvMeta.Add(new Vector4(s1, amp, s2, 1.0f));
                displacedCount++;
            }

            mesh.vertices = vertices;
            mesh.SetUVs(uvChannel, uvMeta);
            mesh.bounds = ExpandBounds(mesh.bounds, options.scrambleAmplitude * 2.5f);
            return mesh;
        }

        private static float ComputeVertexAmplitude(
            bool isSkinned,
            bool hasWeights,
            BoneWeight[] boneWeights,
            int index,
            ShieldOptions options)
        {
            if (!isSkinned || !hasWeights)
            {
                return options.scrambleAmplitude;
            }

            BoneWeight bw = boneWeights[index];
            float wMax = Mathf.Max(Mathf.Max(bw.weight0, bw.weight1), Mathf.Max(bw.weight2, bw.weight3));
            if (wMax >= 0.9995f)
            {
                return options.scrambleAmplitude;
            }
            if (options.rigidVerticesOnly)
            {
                return 0f;
            }
            float rest = 1.0f - Mathf.Clamp01(wMax);
            float analyticCap = options.maxJointLbsError / Mathf.Max(1e-5f, 5.0f * rest);
            return Mathf.Min(options.scrambleAmplitude, analyticCap);
        }

        private static bool[] DetectBlendShapeNormalDeltas(Mesh mesh, int vertCount)
        {
            var flags = new bool[vertCount];
            int shapeCount = mesh.blendShapeCount;
            if (shapeCount == 0)
            {
                return flags;
            }

            var deltaVerts = new Vector3[vertCount];
            var deltaNormals = new Vector3[vertCount];
            var deltaTangents = new Vector3[vertCount];

            for (int s = 0; s < shapeCount; s++)
            {
                int frameCount = mesh.GetBlendShapeFrameCount(s);
                for (int f = 0; f < frameCount; f++)
                {
                    mesh.GetBlendShapeFrameVertices(s, f, deltaVerts, deltaNormals, deltaTangents);
                    for (int i = 0; i < vertCount; i++)
                    {
                        if (!flags[i] &&
                            (deltaNormals[i].sqrMagnitude > 1e-8f || deltaTangents[i].sqrMagnitude > 1e-8f))
                        {
                            flags[i] = true;
                        }
                    }
                }
            }

            return flags;
        }

        private static Bounds ExpandBounds(Bounds b, float margin)
        {
            b.Expand(new Vector3(margin * 2f, margin * 2f, margin * 2f));
            return b;
        }
    }
}
