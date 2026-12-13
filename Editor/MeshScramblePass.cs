using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Clones meshes on compatible renderers and applies LBS-safe, rest-pose bone-scale-compensated
    /// TBN local-space vertex scrambling (plus optional reversible UV0 encryption) for 56-bit OSC XTEA (0 LUT, 0 CRT).
    /// </summary>
    internal sealed class MeshScramblePass : Pass<MeshScramblePass>
    {
        public const string KeyPropertyName = "_OasKey";
        public const string AmpScalePropertyName = "_OasAmplitudeScale";
        public const string OscSaltLoPropertyName = "_OasSaltLo";
        public const string OscSaltHiPropertyName = "_OasSaltHi";
        public const string UvEncryptedPropertyName = "_OasUvEncrypted";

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
            Mesh mesh,
            out int scaledBoneCount,
            out float maxScaleDev,
            out string worstBone,
            out Vector3 worstScale)
        {
            scaledBoneCount = 0;
            maxScaleDev = 0f;
            worstBone = null;
            worstScale = Vector3.one;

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

                float sx = m.GetColumn(0).magnitude;
                float sy = m.GetColumn(1).magnitude;
                float sz = m.GetColumn(2).magnitude;
                float dev = Mathf.Max(Mathf.Abs(sx - 1f), Mathf.Max(Mathf.Abs(sy - 1f), Mathf.Abs(sz - 1f)));
                if (dev > 0.02f)
                {
                    scaledBoneCount++;
                }
                if (dev > maxScaleDev)
                {
                    maxScaleDev = dev;
                    worstBone = bone.name;
                    worstScale = new Vector3(sx, sy, sz);
                }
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

        private static bool SupportsUv0Encryption(
            Renderer renderer,
            bool autoSwapUnsupported,
            bool autoAdaptLilToon)
        {
            if (renderer == null) return false;
            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0) return false;

            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null) continue;
                bool ok = autoSwapUnsupported
                    || m.HasProperty(UvEncryptedPropertyName)
                    || (autoAdaptLilToon && LilToonAdapter.IsStockLilToonShader(m.shader));
                if (!ok)
                {
                    return false;
                }
            }
            return true;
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

            int scaledBoneCount = 0;
            float maxScaleDev = 0f;
            string worstBone = null;
            Vector3 worstScale = Vector3.one;
            Matrix4x4[] boneLin = isSkinned && hasWeights
                ? BuildRestPoseBoneLinearMatrices(
                    renderer as SkinnedMeshRenderer,
                    mesh,
                    out scaledBoneCount,
                    out maxScaleDev,
                    out worstBone,
                    out worstScale)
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
            bool encryptUv0 = options.encryptMeshUv0 && SupportsUv0Encryption(renderer, options.autoSwapUnsupportedShaders, options.autoAdaptLilToon);
            Vector2[] uv0Arr = encryptUv0 ? mesh.uv : null;
            if (encryptUv0 && (uv0Arr == null || uv0Arr.Length != vertCount))
            {
                encryptUv0 = false;
            }
            bool anyUvEncrypted = false;
            displacedCount = 0;
            int skippedDegenerateCount = 0;
            float maxMeshDisplacement = 0f;

            Vector3 rawN;
            List<Vector4> existingUv3 = new List<Vector4>();
            mesh.GetUVs(uvChannel, existingUv3);
            if (existingUv3.Count == vertCount)
            {
                bool hasNonZeroUv3 = false;
                for (int u = 0; u < vertCount; u++)
                {
                    if (existingUv3[u].sqrMagnitude > 1e-8f)
                    {
                        hasNonZeroUv3 = true;
                        break;
                    }
                }
                if (hasNonZeroUv3)
                {
                    Debug.LogWarning(
                        $"[OpenAvatarShield] 网格 '{srcMesh.name}' 在 UV{uvChannel} 通道已有非零数据，写入解密元数据将覆盖该通道（若材质依赖 UV{uvChannel} 描边向量或遮罩，请留意）。");
                }
            }

            for (int i = 0; i < vertCount; i++)
            {
                if (allowedVerts != null && !allowedVerts[i])
                {
                    uvMeta.Add(Vector4.zero);
                    uvSplitSecond.Add(Vector2.zero);
                    continue;
                }

                var (nonce0, nonce1) = XteaCipher.ComputeVertexNonces(i, meshSalt);
                if (encryptUv0)
                {
                    Vector2 uvDelta = XteaCipher.ComputeUv0Delta(nonce0, nonce1, state.XteaK0, state.XteaK1, state.XteaK2, state.XteaK3);
                    uv0Arr[i] += uvDelta;
                    anyUvEncrypted = true;
                }

                rawN = normals[i];
                float nLenSq = rawN.sqrMagnitude;
                if (nLenSq < 1e-4f || hasBsNormalOrTangentDelta[i] || !hasTangents)
                {
                    uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                    uvSplitSecond.Add(new Vector2(nonce1, 1f));
                    continue;
                }

                Vector4 rawT = tangents[i];
                if (Mathf.Abs(rawT.w) < 0.5f)
                {
                    skippedDegenerateCount++;
                    uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                    uvSplitSecond.Add(new Vector2(nonce1, 1f));
                    continue;
                }
                Vector3 tRawXyz = new Vector3(rawT.x, rawT.y, rawT.z);
                float handedness = rawT.w < 0f ? -1f : 1f;

                float amp = ComputeVertexAmplitude(isSkinned, hasWeights, boneWeights, i, options);
                if (amp <= 1e-6f)
                {
                    uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                    uvSplitSecond.Add(new Vector2(nonce1, 1f));
                    continue;
                }

                Vector3 N;
                Vector3 T;
                Vector3 B;
                bool useSkinInv = false;
                Matrix4x4 invA = Matrix4x4.identity;

                if (boneLin != null && TryComputeVertexSkinMatrix(boneWeights[i], boneLin, out Matrix4x4 skinA))
                {
                    float det = skinA.determinant;
                    if (det <= 1e-6f)
                    {
                        // Zero-scale collapsed or negative-scale mirrored bone: leave untouched to avoid NaN/handedness flip.
                        skippedDegenerateCount++;
                        uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                        uvSplitSecond.Add(new Vector2(nonce1, 1f));
                        continue;
                    }

                    invA = skinA.inverse;
                    Matrix4x4 invTransA = invA.transpose;

                    Vector3 nDirect = skinA.MultiplyVector(rawN);
                    Vector3 nInvT = invTransA.MultiplyVector(rawN);
                    if (nDirect.sqrMagnitude < 1e-4f || nInvT.sqrMagnitude < 1e-4f)
                    {
                        skippedDegenerateCount++;
                        uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                        uvSplitSecond.Add(new Vector2(nonce1, 1f));
                        continue;
                    }

                    N = nDirect.normalized;
                    Vector3 nItNorm = nInvT.normalized;
                    float normAnisoErr = (N - nItNorm).magnitude;
                    if (normAnisoErr > 1e-4f)
                    {
                        float anisoCap = options.maxJointLbsError / Mathf.Max(1e-5f, 1.7320508f * normAnisoErr);
                        amp = Mathf.Min(amp, anisoCap);
                        if (amp <= 1e-6f)
                        {
                            uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                            uvSplitSecond.Add(new Vector2(nonce1, 1f));
                            continue;
                        }
                    }

                    Vector3 tDirect = skinA.MultiplyVector(tRawXyz);
                    Vector3 tProj = tDirect - N * Vector3.Dot(tDirect, N);
                    float tLenSq = tProj.sqrMagnitude;
                    if (tLenSq < 1e-4f)
                    {
                        skippedDegenerateCount++;
                        uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                        uvSplitSecond.Add(new Vector2(nonce1, 1f));
                        continue;
                    }

                    T = tProj / Mathf.Sqrt(tLenSq);
                    B = Vector3.Cross(N, T) * handedness;
                    useSkinInv = true;
                }
                else
                {
                    N = rawN / Mathf.Sqrt(nLenSq);
                    Vector3 tProj = tRawXyz - N * Vector3.Dot(tRawXyz, N);
                    float tLenSq = tProj.sqrMagnitude;
                    if (tLenSq < 1e-4f)
                    {
                        skippedDegenerateCount++;
                        uvMeta.Add(new Vector4(nonce0, 0f, nonce1, 1f));
                        uvSplitSecond.Add(new Vector2(nonce1, 1f));
                        continue;
                    }
                    T = tProj / Mathf.Sqrt(tLenSq);
                    B = Vector3.Cross(N, T) * handedness;
                }

                Vector3 raw = XteaCipher.ComputeTbnDisplacement(
                    nonce0, nonce1, state.XteaK0, state.XteaK1, state.XteaK2, state.XteaK3);
                Vector3 delta = raw * amp;
                Vector3 tbnOffset = N * delta.x + T * delta.y + B * delta.z;
                Vector3 meshOffset = useSkinInv ? invA.MultiplyVector(tbnOffset) : tbnOffset;

                vertices[i] += meshOffset;
                float offMag = meshOffset.magnitude;
                if (offMag > maxMeshDisplacement)
                {
                    maxMeshDisplacement = offMag;
                }

                uvMeta.Add(new Vector4(nonce0, amp, nonce1, 1.0f));
                uvSplitSecond.Add(new Vector2(nonce1, 1.0f));
                displacedCount++;
            }

            if (anyUvEncrypted)
            {
                mesh.uv = uv0Arr;
                if (renderer != null)
                {
                    state.UvEncryptedRenderers.Add(renderer);
                }
                state.UvEncryptedMeshCount++;
            }

            if (scaledBoneCount > 0 || skippedDegenerateCount > 0)
            {
                Debug.Log(
                    $"[OpenAvatarShield] 网格 '{srcMesh.name}' 绑定姿态骨骼缩放自适应补偿已生效：" +
                    $"检测到 {scaledBoneCount} 根非 1.0 缩放骨骼（最大偏差 '{worstBone ?? "N/A"}' scale=({worstScale.x:F3},{worstScale.y:F3},{worstScale.z:F3})），" +
                    $"跳过退化/镜像骨骼顶点 {skippedDegenerateCount} 个。");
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
                            (deltaNormals[i].sqrMagnitude > 1e-10f || deltaTangents[i].sqrMagnitude > 1e-10f))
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
