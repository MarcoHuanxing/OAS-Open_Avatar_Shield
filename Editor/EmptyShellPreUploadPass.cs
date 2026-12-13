using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Runs ONLY when a brand-new Avatar has no official avtr_ blueprintId during a real VRChat upload
    /// and autoEmptyShellPreUpload is enabled. Strips all real avatar meshes, materials, textures, and
    /// playable controllers from the NDMF build clone (original scene Avatar stays 100% untouched) and
    /// substitutes a tiny 12-triangle cube placeholder so VRChat assigns an official avtr_ ID without
    /// ever uploading unencrypted or unsalted real assets.
    /// </summary>
    internal sealed class EmptyShellPreUploadPass : Pass<EmptyShellPreUploadPass>
    {
        public override string DisplayName => "OpenAvatarShield: Empty-Shell Blueprint Pre-Registration";

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.IsEmptyShellPreUpload)
            {
                return;
            }

            GameObject root = context.AvatarRootObject;
            var keepTransforms = new HashSet<Transform> { root.transform };

            // Keep Humanoid skeleton chain so VRCSDK3 Humanoid rig validation succeeds cleanly
            var animator = root.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
            {
                foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (bone == HumanBodyBones.LastBone) continue;
                    Transform bt = animator.GetBoneTransform(bone);
                    while (bt != null && bt != root.transform)
                    {
                        keepTransforms.Add(bt);
                        bt = bt.parent;
                    }
                }
            }

            // Strip all Renderers, MeshFilters, Dynamics, Audio, Lights, Particles, Colliders, Rigidbodies
            var allComps = root.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < allComps.Length; i++)
            {
                Component c = allComps[i];
                if (c == null || c is Transform || c is Animator)
                {
                    continue;
                }
                string fullName = c.GetType().FullName ?? string.Empty;
                bool isVrcDynamics = fullName.StartsWith("VRC.SDK3.Dynamics.", StringComparison.Ordinal);
                if (isVrcDynamics ||
                    c is Renderer ||
                    c is MeshFilter ||
                    c is AudioSource ||
                    c is Light ||
                    c is ParticleSystem ||
                    c is Collider ||
                    c is Rigidbody)
                {
                    UnityEngine.Object.DestroyImmediate(c);
                }
            }

            // Remove all non-bone child GameObjects (bottom-up) so zero real avatar hierarchy remains
            var allTransforms = root.GetComponentsInChildren<Transform>(includeInactive: true);
            for (int i = allTransforms.Length - 1; i >= 0; i--)
            {
                Transform tf = allTransforms[i];
                if (tf != null && tf != root.transform && !keepTransforms.Contains(tf))
                {
                    UnityEngine.Object.DestroyImmediate(tf.gameObject);
                }
            }

            // Attach a tiny 12-triangle placeholder cube so VRCSDK3 sees a valid renderer
            var placeholder = new GameObject("OAS_EmptyShell_Placeholder");
            placeholder.transform.SetParent(root.transform, false);
            placeholder.transform.localPosition = new Vector3(0f, 0.8f, 0f);
            placeholder.transform.localScale = new Vector3(0.15f, 0.15f, 0.15f);
            var mf = placeholder.AddComponent<MeshFilter>();
            mf.sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var mr = placeholder.AddComponent<MeshRenderer>();
            Shader sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            if (sh != null)
            {
                var mat = new Material(sh) { name = "OAS_EmptyShell_Mat" };
                mat.color = new Color(0.22f, 0.74f, 0.97f, 1f);
                context.AssetSaver.SaveAsset(mat);
                mr.sharedMaterial = mat;
            }

#if OAS_VRCSDK3_AVATARS
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (descriptor != null)
            {
                descriptor.customizeAnimationLayers = false;
                if (descriptor.baseAnimationLayers != null)
                {
                    var layers = descriptor.baseAnimationLayers;
                    for (int i = 0; i < layers.Length; i++)
                    {
                        layers[i].isDefault = true;
                        layers[i].animatorController = null;
                    }
                    descriptor.baseAnimationLayers = layers;
                }
                if (descriptor.specialAnimationLayers != null)
                {
                    var layers = descriptor.specialAnimationLayers;
                    for (int i = 0; i < layers.Length; i++)
                    {
                        layers[i].isDefault = true;
                        layers[i].animatorController = null;
                    }
                    descriptor.specialAnimationLayers = layers;
                }
                descriptor.customExpressions = false;
                descriptor.expressionParameters = null;
                descriptor.expressionsMenu = null;
                descriptor.VisemeSkinnedMesh = null;
                descriptor.lipSync = VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.Default;
                descriptor.enableEyeLook = false;
            }
#endif

            Debug.LogWarning(
                "[OpenAvatarShield] 新模型尚未获取官方 avtr_ 蓝图 ID：本次构建已自动替换为空壳占位包（不含任何真实网格/贴图/动画）。" +
                "待 VRChat SDK 上传完成并自动填入 PipelineManager.blueprintId 后，请再点一次 Build & Publish，即可自动使用该 avtr_ ID 加盐并加密上传完整模型！");
        }
    }
}
