using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones meshes on compatible renderers and applies LBS-safe, rest-pose bone-scale-compensated
    /// TBN local-space vertex scrambling for 56-bit OSC XTEA (0 LUT, 0 CRT).
    /// </summary>
    internal sealed class MeshScramblePass : Pass<MeshScramblePass>
    {
        public const string KeyPropertyName = "_OasKey";
        public const string AmpScalePropertyName = "_OasAmplitudeScale";
        public const string OscSaltLoPropertyName = "_OasSaltLo";
        public const string OscSaltHiPropertyName = "_OasSaltHi";

        public override string DisplayName => "OpenAvatarShield: TBN Mesh Vertex Scramble";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null || state.OscKeyLimbs == null)
            {
                return;
            }

            // Fallback stand-in model is normally prepared in BuildPhase.Transforming (before Modular Avatar);
            // keep a guarded safety call here in case an alternate pipeline invoked MeshScramblePass directly.
            if (!state.FallbackPrepared)
            {
                FallbackRobotBuilder.PrepareFallbackObject(context, state);
            }

            var options = state.Options;
            int uvChannel = Mathf.Clamp(options.metadataUvChannel, 2, 7);
            if (uvChannel != 3)
            {
                Debug.LogWarning(
                    $"[OpenAvatarShield] metadataUvChannel 当前为 {uvChannel}（非默认 3）：内置 Toon 与 lilToon 附带着色器固定读取 UV3/UV4（TEXCOORD3/TEXCOORD4），修改通道可能导致无法解密。");
            }

            // 1. SkinnedMeshRenderers
            var smrs = context.AvatarRootObject.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            foreach (var smr in smrs)
            {
                if (smr == null || smr.sharedMesh == null || state.IsExcludedRenderer(smr))
                {
                    continue;
                }

                if (!IsRendererSupported(smr, options.autoSwapUnsupportedShaders, options.autoAdaptLilToon))
                {
                    state.SkippedRendererCount++;
                    Debug.LogWarning(
                        $"[OpenAvatarShield] Skipping SkinnedMeshRenderer '{smr.name}': none of its materials declare '{OscSaltLoPropertyName}'. " +
                        "Include OpenAvatarShieldOsc.hlsl, enable 'autoAdaptLilToon', or enable 'autoSwapUnsupportedShaders'.");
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
                string bpSaltPrefix = options.bindBlueprintSalt ? (state.EffectiveBlueprintId + "|") : string.Empty;
                Mesh cloned = ScrambleMesh(
                    origMesh,
                    renderer: smr,
                    isSkinned: true,
                    meshKey: bpSaltPrefix + smr.name + "|" + origMesh.name,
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

                    if (!IsRendererSupported(mr, options.autoSwapUnsupportedShaders, options.autoAdaptLilToon))
                    {
                        state.SkippedRendererCount++;
                        Debug.LogWarning(
                            $"[OpenAvatarShield] Skipping MeshRenderer '{mr.name}': none of its materials declare '{OscSaltLoPropertyName}'.");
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
                    string bpSaltPrefix = options.bindBlueprintSalt ? (state.EffectiveBlueprintId + "|") : string.Empty;
                    Mesh cloned = ScrambleMesh(
                        origMesh,
                        renderer: mr,
                        isSkinned: false,
                        meshKey: bpSaltPrefix + mr.name + "|" + origMesh.name,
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

        private static bool IsMaterialSupported(
            Material mat,
            bool autoSwapUnsupported,
            bool autoAdaptLilToon)
        {
            if (mat == null)
            {
                return false;
            }
            if (autoSwapUnsupported)
            {
                return true;
            }
            if (mat.HasProperty(OscSaltLoPropertyName))
            {
                return true;
            }
            if (autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(mat.shader))
            {
                return true;
            }
            return false;
        }

        internal static bool IsRendererSupported(
            Renderer renderer,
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

            for (int i = 0; i < mats.Length; i++)
            {
                if (IsMaterialSupported(mats[i], autoSwapUnsupported, autoAdaptLilToon))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool[] BuildSupportedVertexMask(
            Renderer renderer,
            Mesh mesh,
            bool autoSwapUnsupported,
            bool autoAdaptLilToon)
        {
            if (autoSwapUnsupported || renderer == null || mesh == null)
            {
                return null;
            }

            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0)
            {
                return null;
            }

            int subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0)
            {
                return null;
            }

            var subSupported = new bool[subMeshCount];
            var unsupportedDetails = new List<string>();
            for (int s = 0; s < subMeshCount; s++)
            {
                Material m = s < mats.Length ? mats[s] : mats[mats.Length - 1];
                bool ok = IsMaterialSupported(m, autoSwapUnsupported, autoAdaptLilToon);
                subSupported[s] = ok;
                if (!ok)
                {
                    string matName = m != null ? m.name : "null";
                    string shName = (m != null && m.shader != null) ? m.shader.name : "null";
                    unsupportedDetails.Add($"slot#{s}:{matName}({shName})");
                }
            }

            // Unity renders any extra material slots beyond mesh.subMeshCount as overlay passes on the last submesh
            // (e.g., lilToonFakeShadow / OutlineOnly / Overlay stacked on a 1-submesh Hair renderer).
            int lastSub = subMeshCount - 1;
            for (int extra = subMeshCount; extra < mats.Length; extra++)
            {
                Material m = mats[extra];
                if (!IsMaterialSupported(m, autoSwapUnsupported, autoAdaptLilToon))
                {
                    subSupported[lastSub] = false;
                    string matName = m != null ? m.name : "null";
                    string shName = (m != null && m.shader != null) ? m.shader.name : "null";
                    unsupportedDetails.Add($"extraSlot#{extra}->sub#{lastSub}:{matName}({shName})");
                }
            }

            if (unsupportedDetails.Count == 0)
            {
                return null;
            }

            Debug.LogWarning(
                $"[OpenAvatarShield] 渲染器 '{renderer.name}' 含有未适配材质槽 [{string.Join(", ", unsupportedDetails)}]，" +
                "对应子网格顶点将保持原位以免无法解密。如需保护这些槽位，请勾选「不兼容材质自动换内置 Toon」或更换为受支持的着色器。");

            int vertCount = mesh.vertexCount;
            var inSupported = new bool[vertCount];
            var inUnsupported = new bool[vertCount];
            for (int s = 0; s < subMeshCount; s++)
            {
                int[] tris = mesh.GetTriangles(s);
                if (tris == null)
                {
                    continue;
                }
                bool[] target = subSupported[s] ? inSupported : inUnsupported;
                for (int t = 0; t < tris.Length; t++)
                {
                    int v = tris[t];
                    if (v >= 0 && v < vertCount)
                    {
                        target[v] = true;
                    }
                }
            }

            var allowed = new bool[vertCount];
            for (int v = 0; v < vertCount; v++)
            {
                allowed[v] = inSupported[v] && !inUnsupported[v];
            }
            return allowed;
        }

        private static Matrix4x4[] BuildRestPoseBoneLinearMatrices(
            SkinnedMeshRenderer smr,
            Mesh mesh)
        {
            if (smr == null || mesh == null)
            {
                return null;
            }
            Transform[] bones = smr.bones;
            Matrix4x4[] bindposes = mesh.bindposes;
            if (bones == null || bindposes == null)
            {
                return null;
            }
            int count = Mathf.Min(bones.Length, bindposes.Length);
            if (count <= 0)
            {
                return null;
            }

            var boneLin = new Matrix4x4[count];
            for (int b = 0; b < count; b++)
            {
                Transform bone = bones[b];
                if (bone == null)
                {
                    boneLin[b] = Matrix4x4.identity;
                    continue;
                }

                Matrix4x4 m = bone.localToWorldMatrix * bindposes[b];
                m.m03 = 0f; m.m13 = 0f; m.m23 = 0f;
                m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
                boneLin[b] = m;
            }

            return boneLin;
        }

        private static bool TryComputeVertexSkinMatrix(BoneWeight bw, Matrix4x4[] boneLin, out Matrix4x4 skinMat)
        {
            skinMat = Matrix4x4.zero;
            int len = boneLin.Length;
            float wSum = 0f;

            if (bw.weight0 > 0f && bw.boneIndex0 >= 0 && bw.boneIndex0 < len)
            {
                AccumulateMatrix(ref skinMat, boneLin[bw.boneIndex0], bw.weight0);
                wSum += bw.weight0;
            }
            if (bw.weight1 > 0f && bw.boneIndex1 >= 0 && bw.boneIndex1 < len)
            {
                AccumulateMatrix(ref skinMat, boneLin[bw.boneIndex1], bw.weight1);
                wSum += bw.weight1;
            }
            if (bw.weight2 > 0f && bw.boneIndex2 >= 0 && bw.boneIndex2 < len)
            {
                AccumulateMatrix(ref skinMat, boneLin[bw.boneIndex2], bw.weight2);
                wSum += bw.weight2;
            }
            if (bw.weight3 > 0f && bw.boneIndex3 >= 0 && bw.boneIndex3 < len)
            {
                AccumulateMatrix(ref skinMat, boneLin[bw.boneIndex3], bw.weight3);
                wSum += bw.weight3;
            }

            if (wSum <= 1e-6f)
            {
                skinMat = Matrix4x4.identity;
                return false;
            }

            float invW = 1f / wSum;
            skinMat.m00 *= invW; skinMat.m01 *= invW; skinMat.m02 *= invW; skinMat.m03 = 0f;
            skinMat.m10 *= invW; skinMat.m11 *= invW; skinMat.m12 *= invW; skinMat.m13 = 0f;
            skinMat.m20 *= invW; skinMat.m21 *= invW; skinMat.m22 *= invW; skinMat.m23 = 0f;
            skinMat.m30 = 0f;    skinMat.m31 = 0f;    skinMat.m32 = 0f;    skinMat.m33 = 1f;
            return true;
        }

        private static void AccumulateMatrix(ref Matrix4x4 dst, Matrix4x4 src, float w)
        {
            dst.m00 += src.m00 * w; dst.m01 += src.m01 * w; dst.m02 += src.m02 * w;
            dst.m10 += src.m10 * w; dst.m11 += src.m11 * w; dst.m12 += src.m12 * w;
            dst.m20 += src.m20 * w; dst.m21 += src.m21 * w; dst.m22 += src.m22 * w;
        }

        private static Mesh ScrambleMesh(
            Mesh srcMesh,
            Renderer renderer,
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

            Matrix4x4[] boneLin = isSkinned && hasWeights
                ? BuildRestPoseBoneLinearMatrices(renderer as SkinnedMeshRenderer, mesh)
                : null;

            uint meshSalt = XteaCipher.Fnv1a32(meshKey);
            var options = state.Options;
            bool[] allowedVerts = BuildSupportedVertexMask(
                renderer,
                mesh,
                options.autoSwapUnsupportedShaders,
                options.autoAdaptLilToon);

            var uvMeta = new List<Vector4>(vertCount);
            var uvSplitSecond = new List<Vector2>(vertCount);
            displacedCount = 0;
            float maxMeshDisplacement = 0f;

            Vector3 rawN;
            for (int i = 0; i < vertCount; i++)
            {
                if (allowedVerts != null && !allowedVerts[i])
                {
                    uvMeta.Add(Vector4.zero);
                    uvSplitSecond.Add(Vector2.zero);
                    continue;
                }

                var (nonce0, nonce1) = XteaCipher.ComputeVertexNonces(i, meshSalt);

                rawN = normals[i];
                float nLenSq = rawN.sqrMagnitude;
                if (nLenSq < 1e-10f || hasBsNormalOrTangentDelta[i] || !hasTangents)
                {
                    uvMeta.Add(Vector4.zero);
                    uvSplitSecond.Add(Vector2.zero);
                    continue;
                }

                Vector4 rawT = tangents[i];
                Vector3 tRawXyz = new Vector3(rawT.x, rawT.y, rawT.z);
                float handedness = rawT.w < 0f ? -1f : 1f;

                float amp = ComputeVertexAmplitude(isSkinned, hasWeights, boneWeights, i, options);
                if (amp <= 1e-6f)
                {
                    uvMeta.Add(Vector4.zero);
                    uvSplitSecond.Add(Vector2.zero);
                    continue;
                }

                Vector3 bMesh;
                float bLen;

                if (boneLin != null && TryComputeVertexSkinMatrix(boneWeights[i], boneLin, out Matrix4x4 skinA))
                {
                    float det = skinA.determinant;
                    if (det <= 1e-6f)
                    {
                        // Zero-scale collapsed or negative-scale mirrored bone: leave untouched to avoid NaN/handedness flip.
                        uvMeta.Add(Vector4.zero);
                        uvSplitSecond.Add(Vector2.zero);
                        continue;
                    }

                    Matrix4x4 invA = skinA.inverse;
                    Matrix4x4 invTransA = invA.transpose;

                    Vector3 nDirect = skinA.MultiplyVector(rawN);
                    Vector3 nInvT = invTransA.MultiplyVector(rawN);
                    float nDirectLenSq = nDirect.sqrMagnitude;
                    if (nDirectLenSq < 1e-10f || nInvT.sqrMagnitude < 1e-10f)
                    {
                        uvMeta.Add(Vector4.zero);
                        uvSplitSecond.Add(Vector2.zero);
                        continue;
                    }

                    float nLen = Mathf.Sqrt(nDirectLenSq);
                    Vector3 N = nDirect / nLen;
                    Vector3 nItNorm = nInvT.normalized;
                    float normAnisoErr = (N - nItNorm).magnitude;
                    if (normAnisoErr > 1e-4f)
                    {
                        float anisoCap = options.maxJointLbsError / Mathf.Max(1e-5f, 1.7320508f * normAnisoErr);
                        amp = Mathf.Min(amp, anisoCap);
                        if (amp <= 1e-6f)
                        {
                            uvMeta.Add(Vector4.zero);
                            uvSplitSecond.Add(Vector2.zero);
                            continue;
                        }
                    }

                    Vector3 tDirect = skinA.MultiplyVector(tRawXyz);
                    Vector3 tProj = tDirect - N * Vector3.Dot(tDirect, N);
                    float tLenSq = tProj.sqrMagnitude;
                    if (tLenSq < 1e-10f || tLenSq < 1e-6f * tDirect.sqrMagnitude)
                    {
                        uvMeta.Add(Vector4.zero);
                        uvSplitSecond.Add(Vector2.zero);
                        continue;
                    }

                    float tLen = Mathf.Sqrt(tLenSq);
                    Vector3 T = tProj / tLen;
                    bLen = Mathf.Sqrt(nLen * tLen);
                    if (bLen < 1e-4f)
                    {
                        uvMeta.Add(Vector4.zero);
                        uvSplitSecond.Add(Vector2.zero);
                        continue;
                    }

                    Vector3 vB = Vector3.Cross(N, T) * (handedness * bLen);
                    bMesh = invA.MultiplyVector(vB);
                }
                else
                {
                    float nLen = Mathf.Sqrt(nLenSq);
                    Vector3 N = rawN / nLen;
                    Vector3 tProj = tRawXyz - N * Vector3.Dot(tRawXyz, N);
                    float tLenSq = tProj.sqrMagnitude;
                    if (tLenSq < 1e-10f || tLenSq < 1e-6f * tRawXyz.sqrMagnitude)
                    {
                        uvMeta.Add(Vector4.zero);
                        uvSplitSecond.Add(Vector2.zero);
                        continue;
                    }

                    float tLen = Mathf.Sqrt(tLenSq);
                    Vector3 T = tProj / tLen;
                    bLen = Mathf.Sqrt(nLen * tLen);
                    if (bLen < 1e-4f)
                    {
                        uvMeta.Add(Vector4.zero);
                        uvSplitSecond.Add(Vector2.zero);
                        continue;
                    }

                    bMesh = Vector3.Cross(N, T) * (handedness * bLen);
                }

                float ampCoeff = amp / bLen;
                if (ampCoeff <= 1e-6f)
                {
                    uvMeta.Add(Vector4.zero);
                    uvSplitSecond.Add(Vector2.zero);
                    continue;
                }

                Vector3 raw = XteaCipher.ComputeTbnDisplacement(
                    nonce0, nonce1, state.XteaK0, state.XteaK1, state.XteaK2, state.XteaK3);
                Vector3 delta = raw * ampCoeff;
                Vector3 meshOffset = rawN * delta.x + tRawXyz * delta.y + bMesh * delta.z;

                vertices[i] += meshOffset;
                float offMag = meshOffset.magnitude;
                if (offMag > maxMeshDisplacement)
                {
                    maxMeshDisplacement = offMag;
                }

                uvMeta.Add(new Vector4(nonce0, ampCoeff, nonce1, 1.0f));
                uvSplitSecond.Add(new Vector2(nonce1, 1.0f));
                displacedCount++;
            }

            mesh.vertices = vertices;
            mesh.SetUVs(uvChannel, uvMeta);
            // Also populate UV(channel+1) = float2(nonce1, 1.0) so lilToon's float2 uv3 + float2 uv4 reconstruct float4(nonce0, amp, nonce1, 1.0)
            if (uvChannel <= 6)
            {
                mesh.SetUVs(uvChannel + 1, uvSplitSecond);
            }
            mesh.bounds = ExpandBounds(mesh.bounds, Mathf.Max(options.scrambleAmplitude, maxMeshDisplacement) * 2.5f);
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
