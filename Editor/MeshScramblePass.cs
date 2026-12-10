using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones meshes on compatible renderers and applies LBS-safe TBN local-space vertex scrambling
    /// for either OscDualSymmetric (XTEA-64/128, 0 LUT) or OfflineLut (256-entry shuffled LUT) mode.
    /// </summary>
    internal sealed class MeshScramblePass : Pass<MeshScramblePass>
    {
        public const string LutPropertyName = "_OasPermLUT";
        public const string KeyPropertyName = "_OasKey";
        public const string AmpScalePropertyName = "_OasAmplitudeScale";
        public const string OscSaltLoPropertyName = "_OasSaltLo";
        public const string OscSaltHiPropertyName = "_OasSaltHi";

        public override string DisplayName => "OpenAvatarShield: TBN Mesh Vertex Scramble";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null)
            {
                return;
            }
            if (state.Mode == ShieldMode.OfflineLut && state.Secrets == null)
            {
                return;
            }
            if (state.Mode == ShieldMode.OscDualSymmetric && state.OscKeyLimbs == null)
            {
                return;
            }

            // Prepare fallback stand-in model (VRC default Robot / prefab / scene child) AFTER AAO/MA/TTT
            // and register ALL its Renderers as excluded BEFORE scrambling any meshes!
            FallbackRobotBuilder.PrepareFallbackObject(context, state);

            var options = state.Options;
            int uvChannel = Mathf.Clamp(options.metadataUvChannel, 2, 7);

            // 1. SkinnedMeshRenderers
            var smrs = context.AvatarRootObject.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            foreach (var smr in smrs)
            {
                if (smr == null || smr.sharedMesh == null || state.IsExcludedRenderer(smr))
                {
                    continue;
                }

                if (!IsRendererSupported(smr, state.Mode, options.autoSwapUnsupportedShaders, options.autoAdaptLilToon))
                {
                    state.SkippedRendererCount++;
                    string requiredProp = GetRequiredPropertyName(state.Mode);
                    Debug.LogWarning(
                        $"[OpenAvatarShield] Skipping SkinnedMeshRenderer '{smr.name}': none of its materials declare '{requiredProp}'. " +
                        "Include the matching OpenAvatarShield HLSL header, enable 'autoAdaptLilToon', or enable 'autoSwapUnsupportedShaders'.");
                    continue;
                }

                if (!smr.sharedMesh.isReadable)
                {
                    state.SkippedRendererCount++;
                    Debug.LogWarning(
                        $"[OpenAvatarShield] Skipping SkinnedMeshRenderer '{smr.name}': mesh '{smr.sharedMesh.name}' is not Read/Write enabled.");
                    continue;
                }

                Mesh origMesh = smr.sharedMesh;
                Mesh cloned = ScrambleMesh(
                    origMesh,
                    isSkinned: true,
                    meshKey: smr.name + "|" + origMesh.name,
                    state: state,
                    uvChannel: uvChannel,
                    out int displacedCount);

                context.AssetSaver.SaveAsset(cloned);
                ObjectRegistry.RegisterReplacedObject(origMesh, cloned);
                smr.sharedMesh = cloned;
                smr.localBounds = ExpandBounds(smr.localBounds, options.scrambleAmplitude * 2.5f);
                state.ProtectedRenderers.Add(smr);
                state.ScrambledMeshCount++;
                state.ScrambledVertexCount += displacedCount;
                CheckRestPoseBoneScales(smr, cloned);
            }

            // 2. Static MeshRenderers (optional)
            if (options.includeStaticMeshRenderers)
            {
                var mrs = context.AvatarRootObject.GetComponentsInChildren<MeshRenderer>(includeInactive: true);
                foreach (var mr in mrs)
                {
                    if (mr == null || state.IsExcludedRenderer(mr))
                    {
                        continue;
                    }

                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null)
                    {
                        continue;
                    }

                    if (!IsRendererSupported(mr, state.Mode, options.autoSwapUnsupportedShaders, options.autoAdaptLilToon))
                    {
                        state.SkippedRendererCount++;
                        string requiredProp = GetRequiredPropertyName(state.Mode);
                        Debug.LogWarning(
                            $"[OpenAvatarShield] Skipping MeshRenderer '{mr.name}': none of its materials declare '{requiredProp}'.");
                        continue;
                    }

                    if (!mf.sharedMesh.isReadable)
                    {
                        state.SkippedRendererCount++;
                        Debug.LogWarning(
                            $"[OpenAvatarShield] Skipping MeshRenderer '{mr.name}': mesh '{mf.sharedMesh.name}' is not Read/Write enabled.");
                        continue;
                    }

                    Mesh origMesh = mf.sharedMesh;
                    Mesh cloned = ScrambleMesh(
                        origMesh,
                        isSkinned: false,
                        meshKey: mr.name + "|" + origMesh.name,
                        state: state,
                        uvChannel: uvChannel,
                        out int displacedCount);

                    context.AssetSaver.SaveAsset(cloned);
                    ObjectRegistry.RegisterReplacedObject(origMesh, cloned);
                    mf.sharedMesh = cloned;
                    state.ProtectedRenderers.Add(mr);
                    state.ScrambledMeshCount++;
                    state.ScrambledVertexCount += displacedCount;
                }
            }
        }

        internal static string GetRequiredPropertyName(ShieldMode mode)
        {
            return mode == ShieldMode.OscDualSymmetric ? OscSaltLoPropertyName : LutPropertyName;
        }

        internal static bool IsRendererSupported(
            Renderer renderer,
            ShieldMode mode,
            bool autoSwapUnsupported,
            bool autoAdaptLilToon = true)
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

            string requiredProp = GetRequiredPropertyName(mode);
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] == null)
                {
                    continue;
                }
                if (mats[i].HasProperty(requiredProp))
                {
                    return true;
                }
                if (autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(mats[i].shader))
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
            ShieldBuildContext state,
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
            if (vertices == null || vertices.Length != vertCount)
            {
                Debug.LogWarning($"[OpenAvatarShield] Mesh '{srcMesh.name}' vertices could not be read; leaving untouched.");
                displacedCount = 0;
                return mesh;
            }

            Vector3[] normals = mesh.normals;
            if (normals == null || normals.Length != vertCount)
            {
                mesh.RecalculateNormals();
                normals = mesh.normals;
            }
            if (normals == null || normals.Length != vertCount)
            {
                Debug.LogWarning($"[OpenAvatarShield] Mesh '{srcMesh.name}' normals unavailable; leaving untouched.");
                displacedCount = 0;
                return mesh;
            }

            Vector4[] tangents = mesh.tangents;
            if (tangents == null || tangents.Length != vertCount)
            {
                mesh.RecalculateTangents();
                tangents = mesh.tangents;
            }
            bool hasTangents = tangents != null && tangents.Length == vertCount;

            BoneWeight[] boneWeights = isSkinned ? mesh.boneWeights : null;
            bool hasWeights = boneWeights != null && boneWeights.Length == vertCount;
            bool[] hasBsNormalOrTangentDelta = DetectBlendShapeNormalDeltas(mesh, vertCount);

            uint meshSalt = KeyDerivation.Fnv1a32(meshKey);
            var options = state.Options;
            var uvMeta = new List<Vector4>(vertCount);
            var uvSplitSecond = new List<Vector2>(vertCount);
            displacedCount = 0;

            for (int i = 0; i < vertCount; i++)
            {
                Vector3 rawN = normals[i];
                float nLenSq = rawN.sqrMagnitude;
                if (nLenSq < 1e-10f || hasBsNormalOrTangentDelta[i])
                {
                    uvMeta.Add(new Vector4(0f, 0f, 0f, 1f));
                    uvSplitSecond.Add(new Vector2(0f, 1f));
                    continue;
                }

                if (!hasTangents)
                {
                    uvMeta.Add(new Vector4(0f, 0f, 0f, 1f));
                    uvSplitSecond.Add(new Vector2(0f, 1f));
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
                    uvSplitSecond.Add(new Vector2(0f, 1f));
                    continue;
                }

                Vector3 T = tProj / Mathf.Sqrt(tLenSq);
                float handedness = rawT.w < 0f ? -1f : 1f;
                Vector3 B = Vector3.Cross(N, T) * handedness;

                float amp = ComputeVertexAmplitude(isSkinned, hasWeights, boneWeights, i, options);
                if (amp <= 1e-6f)
                {
                    uvMeta.Add(new Vector4(0f, 0f, 0f, 1f));
                    uvSplitSecond.Add(new Vector2(0f, 1f));
                    continue;
                }

                Vector3 delta;
                if (state.Mode == ShieldMode.OscDualSymmetric)
                {
                    var (nonce0, nonce1) = XteaCipher.ComputeVertexNonces(i, meshSalt);
                    Vector3 raw = XteaCipher.ComputeTbnDisplacement(
                        nonce0, nonce1, state.XteaK0, state.XteaK1, state.XteaK2, state.XteaK3);
                    delta = raw * amp;
                    uvMeta.Add(new Vector4(nonce0, amp, nonce1, 1.0f));
                    uvSplitSecond.Add(new Vector2(nonce1, 1.0f));
                }
                else
                {
                    var secrets = state.Secrets;
                    var (s1, s2) = KeyDerivation.ComputeVertexSlots(i, meshSalt, secrets.Perm);
                    int idx1 = s1 + secrets.TargetKey;
                    if (idx1 >= 256) idx1 -= 256;
                    int idx2 = s2 + (255 - secrets.TargetKey);
                    if (idx2 >= 256) idx2 -= 256;

                    Vector3 d1 = secrets.LutOffsets[idx1];
                    Vector3 d2 = secrets.LutOffsets[idx2];
                    delta = ((d1 + d2) * 0.5f) * amp;
                    uvMeta.Add(new Vector4(s1, amp, s2, 1.0f));
                    uvSplitSecond.Add(new Vector2(s2, 1.0f));
                }

                vertices[i] += N * delta.x + T * delta.y + B * delta.z;
                displacedCount++;
            }

            mesh.vertices = vertices;
            mesh.SetUVs(uvChannel, uvMeta);
            // Also populate UV(channel+1) = float2(z, 1.0) so lilToon's float2 uv3 + float2 uv4 reconstruct float4(x, amp, z, 1.0)!
            if (uvChannel <= 6)
            {
                mesh.SetUVs(uvChannel + 1, uvSplitSecond);
            }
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

        private static void CheckRestPoseBoneScales(SkinnedMeshRenderer smr, Mesh mesh)
        {
            if (smr == null || mesh == null)
            {
                return;
            }
            Transform[] bones = smr.bones;
            Matrix4x4[] bindposes = mesh.bindposes;
            if (bones == null || bindposes == null)
            {
                return;
            }
            int count = Mathf.Min(bones.Length, bindposes.Length);
            Matrix4x4 smrW2L = smr.transform.worldToLocalMatrix;
            float maxDev = 0f;
            string worstBone = null;
            Vector3 worstScale = Vector3.one;

            for (int b = 0; b < count; b++)
            {
                Transform bone = bones[b];
                if (bone == null)
                {
                    continue;
                }
                Matrix4x4 m = smrW2L * bone.localToWorldMatrix * bindposes[b];
                float sx = m.GetColumn(0).magnitude;
                float sy = m.GetColumn(1).magnitude;
                float sz = m.GetColumn(2).magnitude;
                float dev = Mathf.Max(Mathf.Abs(sx - 1f), Mathf.Max(Mathf.Abs(sy - 1f), Mathf.Abs(sz - 1f)));
                if (dev > maxDev)
                {
                    maxDev = dev;
                    worstBone = bone.name;
                    worstScale = new Vector3(sx, sy, sz);
                }
            }

            if (maxDev > 0.02f)
            {
                Debug.LogWarning(
                    $"[OpenAvatarShield] 检测到 SkinnedMeshRenderer '{smr.name}' 存在非 1.0 绑定姿态骨骼缩放：" +
                    $"最大偏差骨骼 '{worstBone}' scale=({worstScale.x:F3},{worstScale.y:F3},{worstScale.z:F3})，可能导致局部顶点存在微小残差。");
            }
        }
    }
}
