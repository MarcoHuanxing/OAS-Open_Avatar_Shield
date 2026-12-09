using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.Core;
using VRC.SDK3.Avatars.Components;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Resolves or instantiates the locked-state fallback stand-in model (VRChat SDK default Robot,
    /// user-provided Prefab/FBX/child object, or a zero-dependency procedural mini robot) and
    /// guarantees EVERY Renderer under it is excluded from mesh scrambling, material patching,
    /// texture encryption, and meme renaming.
    /// </summary>
    internal static class FallbackRobotBuilder
    {
        private static readonly string[] SearchRoots =
        {
            "Packages/com.vrchat.avatars/Samples",
            "Assets/Samples",
            "Assets/VRCSDK"
        };

        /// <summary>
        /// Locate VRChat SDK's built-in default Robot prefab or FBX asset if present in the project.
        /// Returns Unity asset path or null if not found.
        /// </summary>
        public static string FindVrcDefaultRobotAssetPath()
        {
            var validRoots = new List<string>();
            for (int i = 0; i < SearchRoots.Length; i++)
            {
                if (AssetDatabase.IsValidFolder(SearchRoots[i]))
                {
                    validRoots.Add(SearchRoots[i]);
                }
            }
            if (validRoots.Count == 0)
            {
                return null;
            }

            string[] guids = AssetDatabase.FindAssets("Robot", validRoots.ToArray());
            string bestPath = null;
            int bestScore = int.MinValue;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                bool isPrefab = path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
                bool isFbx = path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
                if (!isPrefab && !isFbx)
                {
                    continue;
                }

                GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset == null || asset.GetComponentsInChildren<Renderer>(true).Length == 0)
                {
                    continue;
                }

                int score = isPrefab ? 20 : 10;
                if (path.IndexOf("Tutorial_Robot", StringComparison.OrdinalIgnoreCase) >= 0) score += 50;
                if (path.IndexOf("Robot Avatar", StringComparison.OrdinalIgnoreCase) >= 0) score += 40;
                if (path.IndexOf("Dynamics", StringComparison.OrdinalIgnoreCase) >= 0) score += 20;
                if (path.StartsWith("Packages/com.vrchat.avatars/", StringComparison.OrdinalIgnoreCase)) score += 15;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestPath = path;
                }
            }

            return bestPath;
        }

        /// <summary>
        /// Prepare the active fallback object during BuildPhase.Optimizing (after AAO/MA/TTT,
        /// right before MeshScramblePass) and register ALL its Renderers as excluded.
        /// </summary>
        public static void PrepareFallbackObject(BuildContext context, ShieldBuildContext state)
        {
            if (context == null || state == null || state.Options == null)
            {
                return;
            }

            GameObject avatarRoot = context.AvatarRootObject;
            GameObject configured = state.Options.fallbackReplacementObject;

            if (configured != null)
            {
                if (configured.scene.IsValid() && configured.transform.IsChildOf(avatarRoot.transform))
                {
                    state.ActiveFallbackObject = configured;
                }
                else if (!configured.scene.IsValid() || PrefabUtility.IsPartOfPrefabAsset(configured))
                {
                    GameObject inst = UnityEngine.Object.Instantiate(configured, avatarRoot.transform);
                    inst.name = "OAS_Fallback_" + configured.name;
                    inst.transform.localPosition = Vector3.zero;
                    inst.transform.localRotation = Quaternion.identity;
                    SanitizeFallbackInstance(inst);
                    state.ActiveFallbackObject = inst;
                    Debug.Log($"[OpenAvatarShield] 已自动实例化替代模型预制体 '{configured.name}'（已排除网格打乱）。");
                }
            }
            else if (state.Options.lockedMode == LockedPresentationMode.FallbackAndProgressBar
                     && state.Options.useDefaultVrcRobotFallback)
            {
                string robotPath = FindVrcDefaultRobotAssetPath();
                GameObject robotAsset = !string.IsNullOrEmpty(robotPath)
                    ? AssetDatabase.LoadAssetAtPath<GameObject>(robotPath)
                    : null;

                if (robotAsset != null)
                {
                    GameObject inst = UnityEngine.Object.Instantiate(robotAsset, avatarRoot.transform);
                    inst.name = "OAS_DefaultFallbackRobot";
                    inst.transform.localPosition = Vector3.zero;
                    inst.transform.localRotation = Quaternion.identity;
                    SanitizeFallbackInstance(inst);
                    state.ActiveFallbackObject = inst;
                    Debug.Log($"[OpenAvatarShield] 已自动加载 VRC 默认机器人作为未解锁替代模型 ('{robotPath}')，且已排除网格打乱。");
                }
                else
                {
                    state.ActiveFallbackObject = BuildProceduralVrcRobot(context, avatarRoot.transform);
                    Debug.Log("[OpenAvatarShield] 未在工程中找到 VRCSDK 示例机器人，已自动生成内置简化版 VRC 机器人作为替代模型（已排除网格打乱）。");
                }
            }

            if (state.ActiveFallbackObject != null)
            {
                foreach (var r in state.ActiveFallbackObject.GetComponentsInChildren<Renderer>(true))
                {
                    if (r != null)
                    {
                        state.ExcludedRenderers.Add(r);
                    }
                }
            }
        }

        private static void SanitizeFallbackInstance(GameObject root)
        {
            if (root == null) return;

#if OAS_VRCSDK3_AVATARS
            foreach (var d in root.GetComponentsInChildren<VRCAvatarDescriptor>(true))
            {
                UnityEngine.Object.DestroyImmediate(d);
            }
            foreach (var pm in root.GetComponentsInChildren<PipelineManager>(true))
            {
                UnityEngine.Object.DestroyImmediate(pm);
            }
#endif
            foreach (var comp in root.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                string fullName = comp.GetType().FullName ?? string.Empty;
                if (fullName.StartsWith("VRC.SDK3.Dynamics.", StringComparison.Ordinal))
                {
                    UnityEngine.Object.DestroyImmediate(comp);
                }
            }

            foreach (var a in root.GetComponentsInChildren<Animator>(true))
            {
                UnityEngine.Object.DestroyImmediate(a);
            }
            foreach (var c in root.GetComponentsInChildren<Collider>(true))
            {
                UnityEngine.Object.DestroyImmediate(c);
            }
            foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true))
            {
                UnityEngine.Object.DestroyImmediate(rb);
            }
            foreach (var cam in root.GetComponentsInChildren<Camera>(true))
            {
                UnityEngine.Object.DestroyImmediate(cam);
            }
            foreach (var al in root.GetComponentsInChildren<AudioListener>(true))
            {
                UnityEngine.Object.DestroyImmediate(al);
            }
        }

        private static GameObject BuildProceduralVrcRobot(BuildContext context, Transform parent)
        {
            var root = new GameObject("OAS_DefaultFallbackRobot");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;

            Shader std = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            var bodyMat = new Material(std) { name = "OAS_RobotBody_Mat" };
            bodyMat.color = new Color(0.84f, 0.88f, 0.94f, 1f);
            var jointMat = new Material(std) { name = "OAS_RobotJoint_Mat" };
            jointMat.color = new Color(0.24f, 0.30f, 0.38f, 1f);
            var visorMat = new Material(std) { name = "OAS_RobotVisor_Mat" };
            visorMat.color = new Color(0.18f, 0.78f, 1.0f, 1f);
            if (visorMat.HasProperty("_EmissionColor"))
            {
                visorMat.EnableKeyword("_EMISSION");
                visorMat.SetColor("_EmissionColor", new Color(0.15f, 0.75f, 1.0f, 1f));
            }

            context.AssetSaver.SaveAsset(bodyMat);
            context.AssetSaver.SaveAsset(jointMat);
            context.AssetSaver.SaveAsset(visorMat);

            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Mesh sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            Mesh cylinder = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");

            AddPart(root.transform, "Head", cube, bodyMat, new Vector3(0f, 1.46f, 0f), new Vector3(0.28f, 0.24f, 0.24f));
            AddPart(root.transform, "Visor", cube, visorMat, new Vector3(0f, 1.47f, 0.115f), new Vector3(0.22f, 0.08f, 0.03f));
            AddPart(root.transform, "AntennaStem", cylinder, jointMat, new Vector3(0f, 1.63f, 0f), new Vector3(0.02f, 0.06f, 0.02f));
            AddPart(root.transform, "AntennaTip", sphere, visorMat, new Vector3(0f, 1.70f, 0f), new Vector3(0.055f, 0.055f, 0.055f));
            AddPart(root.transform, "Neck", cylinder, jointMat, new Vector3(0f, 1.30f, 0f), new Vector3(0.08f, 0.05f, 0.08f));
            AddPart(root.transform, "Torso", cube, bodyMat, new Vector3(0f, 1.02f, 0f), new Vector3(0.38f, 0.48f, 0.22f));
            AddPart(root.transform, "ChestCore", sphere, visorMat, new Vector3(0f, 1.08f, 0.11f), new Vector3(0.10f, 0.10f, 0.04f));
            AddPart(root.transform, "ArmL", cylinder, jointMat, new Vector3(-0.27f, 0.98f, 0f), new Vector3(0.09f, 0.26f, 0.09f));
            AddPart(root.transform, "ArmR", cylinder, jointMat, new Vector3(0.27f, 0.98f, 0f), new Vector3(0.09f, 0.26f, 0.09f));
            AddPart(root.transform, "LegL", cylinder, jointMat, new Vector3(-0.11f, 0.39f, 0f), new Vector3(0.11f, 0.38f, 0.11f));
            AddPart(root.transform, "LegR", cylinder, jointMat, new Vector3(0.11f, 0.39f, 0f), new Vector3(0.11f, 0.38f, 0.11f));

            return root;
        }

        private static void AddPart(
            Transform parent,
            string name,
            Mesh mesh,
            Material mat,
            Vector3 localPos,
            Vector3 localScale)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
        }
    }
}
