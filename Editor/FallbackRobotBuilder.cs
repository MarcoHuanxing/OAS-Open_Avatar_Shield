using System;
using System.Collections.Generic;
using System.Reflection;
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
    /// user-provided Prefab/FBX/child object, or a zero-dependency procedural mini robot) in
    /// BuildPhase.Transforming BEFORE Modular Avatar runs.
    /// When the fallback is a rigged Humanoid/character model, aligns bone hierarchy names and
    /// attaches ModularAvatarMergeArmature via safe reflection (or falls back to a built-in
    /// Humanoid bone merger when Modular Avatar is not installed), while guaranteeing EVERY
    /// fallback Renderer is strictly excluded from scrambling, material patching, and texture encryption.
    /// </summary>
    internal static class FallbackRobotBuilder
    {
        private const string MaMergeArmatureTypeName = "nadena.dev.modular_avatar.core.ModularAvatarMergeArmature";
        private static Type _cachedMaMergeArmatureType;
        private static bool _maTypeLookedUp;

        private static readonly string[] SearchRoots =
        {
            "Packages/com.vrchat.avatars/Samples",
            "Assets/Samples",
            "Assets/VRCSDK"
        };

        private static readonly (HumanBodyBones bone, string[] aliases)[] CanonicalBoneAliases =
        {
            (HumanBodyBones.Hips, new[] { "hips", "pelvis", "bip01pelvis", "mixamorig:hips", "j_bip_c_hips" }),
            (HumanBodyBones.Spine, new[] { "spine", "spine0", "spine1", "j_bip_c_spine" }),
            (HumanBodyBones.Chest, new[] { "chest", "spine2", "upperbody", "j_bip_c_chest" }),
            (HumanBodyBones.UpperChest, new[] { "upperchest", "spine3", "upperbody2", "j_bip_c_upperchest" }),
            (HumanBodyBones.Neck, new[] { "neck", "j_bip_c_neck" }),
            (HumanBodyBones.Head, new[] { "head", "j_bip_c_head" }),
            (HumanBodyBones.LeftShoulder, new[] { "leftshoulder", "shoulderl", "shoulder_l", "shoulder.l", "j_bip_l_shoulder" }),
            (HumanBodyBones.LeftUpperArm, new[] { "leftupperarm", "leftarm", "upperarml", "upperarm_l", "upperarm.l", "arml", "j_bip_l_upperarm" }),
            (HumanBodyBones.LeftLowerArm, new[] { "leftlowerarm", "leftforearm", "leftelbow", "lowerarml", "lowerarm_l", "lowerarm.l", "forearml", "j_bip_l_lowerarm" }),
            (HumanBodyBones.LeftHand, new[] { "lefthand", "leftwrist", "handl", "hand_l", "hand.l", "wristl", "j_bip_l_hand" }),
            (HumanBodyBones.RightShoulder, new[] { "rightshoulder", "shoulderr", "shoulder_r", "shoulder.r", "j_bip_r_shoulder" }),
            (HumanBodyBones.RightUpperArm, new[] { "rightupperarm", "rightarm", "upperarmr", "upperarm_r", "upperarm.r", "armr", "j_bip_r_upperarm" }),
            (HumanBodyBones.RightLowerArm, new[] { "rightlowerarm", "rightforearm", "rightelbow", "lowerarmr", "lowerarm_r", "lowerarm.r", "forearmr", "j_bip_r_lowerarm" }),
            (HumanBodyBones.RightHand, new[] { "righthand", "rightwrist", "handr", "hand_r", "hand.r", "wristr", "j_bip_r_hand" }),
            (HumanBodyBones.LeftUpperLeg, new[] { "leftupperleg", "leftupleg", "leftleg", "leftthigh", "upperlegl", "upperleg_l", "upperleg.l", "legl", "j_bip_l_upperleg" }),
            (HumanBodyBones.LeftLowerLeg, new[] { "leftlowerleg", "leftknee", "leftcalf", "leftshin", "lowerlegl", "lowerleg_l", "lowerleg.l", "kneel", "j_bip_l_lowerleg" }),
            (HumanBodyBones.LeftFoot, new[] { "leftfoot", "leftankle", "footl", "foot_l", "foot.l", "anklel", "j_bip_l_foot" }),
            (HumanBodyBones.LeftToes, new[] { "lefttoes", "lefttoebase", "lefttoe", "toel", "toesl", "toe_l", "toe.l", "j_bip_l_toebase" }),
            (HumanBodyBones.RightUpperLeg, new[] { "rightupperleg", "rightupleg", "rightleg", "rightthigh", "upperlegr", "upperleg_r", "upperleg.r", "legr", "j_bip_r_upperleg" }),
            (HumanBodyBones.RightLowerLeg, new[] { "rightlowerleg", "rightknee", "rightcalf", "rightshin", "lowerlegr", "lowerleg_r", "lowerleg.r", "kneer", "j_bip_r_lowerleg" }),
            (HumanBodyBones.RightFoot, new[] { "rightfoot", "rightankle", "footr", "foot_r", "foot.r", "ankler", "j_bip_r_foot" }),
            (HumanBodyBones.RightToes, new[] { "righttoes", "righttoebase", "righttoe", "toer", "toesr", "toe_r", "toe.r", "j_bip_r_toebase" })
        };

        /// <summary>
        /// Checks whether Modular Avatar (nadena.dev.modular_avatar.core.ModularAvatarMergeArmature)
        /// is loaded in the current Unity project via safe reflection (zero hard asmdef dependency).
        /// </summary>
        public static bool IsModularAvatarInstalled()
        {
            return ResolveMaMergeArmatureType() != null;
        }

        private static Type ResolveMaMergeArmatureType()
        {
            if (_maTypeLookedUp)
            {
                return _cachedMaMergeArmatureType;
            }
            _maTypeLookedUp = true;

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type t = assemblies[i].GetType(MaMergeArmatureTypeName, throwOnError: false);
                if (t != null && typeof(Component).IsAssignableFrom(t))
                {
                    _cachedMaMergeArmatureType = t;
                    return t;
                }
            }
            return null;
        }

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
        /// Prepare the active fallback object during BuildPhase.Transforming (BEFORE Modular Avatar),
        /// register ALL its Renderers as excluded/fallback, and merge its armature if it is a rigged model.
        /// </summary>
        public static void PrepareFallbackObject(BuildContext context, ShieldBuildContext state)
        {
            if (context == null || state == null || state.Options == null)
            {
                return;
            }
            if (state.FallbackPrepared)
            {
                return;
            }
            state.FallbackPrepared = true;

            GameObject avatarRoot = context.AvatarRootObject;
            GameObject configured = state.Options.fallbackReplacementObject;
            Dictionary<HumanBodyBones, Transform> fallbackHumanoidBones = null;

            if (configured != null)
            {
                if (configured.scene.IsValid() && configured.transform.IsChildOf(avatarRoot.transform))
                {
                    state.ActiveFallbackObject = configured;
                    fallbackHumanoidBones = ExtractHumanoidBoneMap(configured);
                }
                else if (!configured.scene.IsValid() || PrefabUtility.IsPartOfPrefabAsset(configured))
                {
                    GameObject inst = UnityEngine.Object.Instantiate(configured, avatarRoot.transform);
                    inst.name = "OAS_Fallback_" + configured.name;
                    inst.transform.localPosition = Vector3.zero;
                    inst.transform.localRotation = Quaternion.identity;
                    // CRITICAL: Read Humanoid bone map BEFORE SanitizeFallbackInstance destroys Animator!
                    fallbackHumanoidBones = ExtractHumanoidBoneMap(inst);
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
                    fallbackHumanoidBones = ExtractHumanoidBoneMap(inst);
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

            if (state.ActiveFallbackObject == null)
            {
                return;
            }

            // Register EVERY Renderer under the fallback BEFORE any armature merge moves objects around!
            var fallbackRenderers = state.ActiveFallbackObject.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < fallbackRenderers.Length; i++)
            {
                Renderer r = fallbackRenderers[i];
                if (r != null)
                {
                    state.ExcludedRenderers.Add(r);
                    state.FallbackRenderers.Add(r);
                }
            }

            if (state.Options.autoMergeFallbackArmature)
            {
                TrySetupFallbackArmatureMerge(context, avatarRoot, state.ActiveFallbackObject, fallbackHumanoidBones, state);
            }
        }

        private static void TrySetupFallbackArmatureMerge(
            BuildContext context,
            GameObject avatarRoot,
            GameObject fallbackRoot,
            Dictionary<HumanBodyBones, Transform> fbBones,
            ShieldBuildContext state)
        {
            var fbSmrs = fallbackRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (fbSmrs == null || fbSmrs.Length == 0)
            {
                state.FallbackMergeMode = "Static";
                return;
            }

            if (HasExistingMergeArmature(fallbackRoot))
            {
                state.FallbackArmatureMerged = true;
                state.FallbackMergeMode = "Existing MA Merge Armature";
                Debug.Log($"[OpenAvatarShield] 替代模型 '{fallbackRoot.name}' 已自带 ModularAvatarMergeArmature，保留原有骨骼合并配置。");
                return;
            }

            var hostBones = ExtractHumanoidBoneMap(avatarRoot);
            TrySupplementBonesByName(avatarRoot.transform, hostBones, skipSubtree: fallbackRoot.transform);

            if (fbBones == null)
            {
                fbBones = new Dictionary<HumanBodyBones, Transform>();
            }
            TrySupplementBonesByName(fallbackRoot.transform, fbBones, skipSubtree: null);

            if (!hostBones.TryGetValue(HumanBodyBones.Hips, out Transform hostHips) || hostHips == null)
            {
                Debug.LogWarning("[OpenAvatarShield] 未能在主模型上找到 Hips 骨骼，跳过替代模型骨骼合并。");
                return;
            }

            if (!fbBones.TryGetValue(HumanBodyBones.Hips, out Transform fbHips) || fbHips == null)
            {
                fbHips = FindFallbackHipsFromSmrs(fbSmrs, fallbackRoot.transform);
                if (fbHips != null)
                {
                    fbBones[HumanBodyBones.Hips] = fbHips;
                }
            }

            if (fbHips == null)
            {
                Debug.LogWarning($"[OpenAvatarShield] 未能在替代模型 '{fallbackRoot.name}' 上找到 Hips/Armature 骨骼，保持独立静态挂载。");
                return;
            }

            int alignedCount = AlignFallbackHierarchyToHost(avatarRoot.transform, fallbackRoot.transform, hostBones, fbBones);

            if (TryAttachModularAvatarMergeArmature(avatarRoot, fallbackRoot, hostHips, fbHips, out string targetPath))
            {
                state.FallbackArmatureMerged = true;
                state.FallbackMergeMode = "Modular Avatar Merge Armature";
                Debug.Log(
                    $"[OpenAvatarShield] 已为替代模型 '{fallbackRoot.name}' 自动挂载 Modular Avatar Merge Armature" +
                    $"（合并目标='{targetPath}'，已对齐 {alignedCount} 根 Humanoid 骨骼）。");
                return;
            }

            int nativeMapped = MergeFallbackArmatureNative(context, fallbackRoot, hostBones, fbBones);
            if (nativeMapped > 0)
            {
                state.FallbackArmatureMerged = true;
                state.FallbackMergeMode = "内置 Humanoid 骨骼合并";
                Debug.Log(
                    $"[OpenAvatarShield] 未检测到 Modular Avatar，已使用内置 Humanoid 骨骼合并为替代模型 '{fallbackRoot.name}' 绑定 {nativeMapped} 根骨骼。");
            }
        }

        private static bool HasExistingMergeArmature(GameObject fallbackRoot)
        {
            Type maType = ResolveMaMergeArmatureType();
            if (maType == null || fallbackRoot == null)
            {
                return false;
            }
            return fallbackRoot.GetComponentInChildren(maType, true) != null;
        }

        private static Dictionary<HumanBodyBones, Transform> ExtractHumanoidBoneMap(GameObject root)
        {
            var map = new Dictionary<HumanBodyBones, Transform>();
            if (root == null)
            {
                return map;
            }

            Animator anim = root.GetComponentInChildren<Animator>(true);
            if (anim == null || !anim.isHuman)
            {
                return map;
            }

            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (bone == HumanBodyBones.LastBone)
                {
                    continue;
                }
                Transform tf = anim.GetBoneTransform(bone);
                if (tf != null)
                {
                    map[bone] = tf;
                }
            }
            return map;
        }

        private static void TrySupplementBonesByName(
            Transform searchRoot,
            Dictionary<HumanBodyBones, Transform> map,
            Transform skipSubtree)
        {
            if (searchRoot == null)
            {
                return;
            }

            var allTransforms = searchRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allTransforms.Length; i++)
            {
                Transform tf = allTransforms[i];
                if (tf == null || tf == searchRoot)
                {
                    continue;
                }
                if (skipSubtree != null && tf.IsChildOf(skipSubtree))
                {
                    continue;
                }

                string norm = NormalizeBoneName(tf.name);
                if (string.IsNullOrEmpty(norm))
                {
                    continue;
                }

                for (int a = 0; a < CanonicalBoneAliases.Length; a++)
                {
                    var entry = CanonicalBoneAliases[a];
                    if (map.ContainsKey(entry.bone))
                    {
                        continue;
                    }
                    for (int k = 0; k < entry.aliases.Length; k++)
                    {
                        if (string.Equals(norm, entry.aliases[k], StringComparison.Ordinal))
                        {
                            map[entry.bone] = tf;
                            break;
                        }
                    }
                }
            }
        }

        private static string NormalizeBoneName(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }
            var chars = new char[raw.Length];
            int n = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == ':')
                {
                    chars[n++] = char.ToLowerInvariant(c);
                }
            }
            string s = new string(chars, 0, n);
            int colon = s.LastIndexOf(':');
            if (colon >= 0 && colon + 1 < s.Length)
            {
                s = s.Substring(colon + 1);
            }
            return s;
        }

        private static Transform FindFallbackHipsFromSmrs(SkinnedMeshRenderer[] smrs, Transform fallbackRoot)
        {
            for (int i = 0; i < smrs.Length; i++)
            {
                var smr = smrs[i];
                if (smr != null && smr.rootBone != null && smr.rootBone.IsChildOf(fallbackRoot))
                {
                    return smr.rootBone;
                }
            }
            return null;
        }

        /// <summary>
        /// Aligns fallback Humanoid bone names and missing intermediate parent bones (e.g. UpperChest)
        /// to match the host avatar's exact bone hierarchy so Modular Avatar's name-based tree merger
        /// matches 100% of limbs across different naming conventions (VRC Robot vs Booth avatars).
        /// </summary>
        private static int AlignFallbackHierarchyToHost(
            Transform avatarRoot,
            Transform fallbackRoot,
            Dictionary<HumanBodyBones, Transform> hostBones,
            Dictionary<HumanBodyBones, Transform> fbBones)
        {
            var hostToFb = new Dictionary<Transform, Transform>();
            var pairs = new List<(Transform hostBone, Transform fbBone)>();

            foreach (var kv in hostBones)
            {
                if (kv.Value != null && fbBones.TryGetValue(kv.Key, out Transform fbBone) && fbBone != null)
                {
                    if (!hostToFb.ContainsKey(kv.Value))
                    {
                        hostToFb[kv.Value] = fbBone;
                        pairs.Add((kv.Value, fbBone));
                    }
                }
            }

            // Sort top-down by host hierarchy depth so ancestors are renamed/inserted before children
            pairs.Sort((a, b) => GetDepth(a.hostBone, avatarRoot).CompareTo(GetDepth(b.hostBone, avatarRoot)));

            int aligned = 0;
            for (int i = 0; i < pairs.Count; i++)
            {
                Transform hostBone = pairs[i].hostBone;
                Transform fbBone = pairs[i].fbBone;
                if (hostBone == null || fbBone == null)
                {
                    continue;
                }

                // 1. Insert any missing intermediate host bones (e.g. Chest -> UpperChest -> Neck)
                var missingChain = new List<Transform>();
                Transform curHostParent = hostBone.parent;
                Transform mappedHostAncestor = null;
                while (curHostParent != null && curHostParent != avatarRoot)
                {
                    if (hostToFb.ContainsKey(curHostParent))
                    {
                        mappedHostAncestor = curHostParent;
                        break;
                    }
                    missingChain.Add(curHostParent);
                    curHostParent = curHostParent.parent;
                }

                if (mappedHostAncestor != null && missingChain.Count > 0)
                {
                    Transform curFbParent = hostToFb[mappedHostAncestor];
                    if (fbBone.IsChildOf(curFbParent) && fbBone.parent == curFbParent)
                    {
                        missingChain.Reverse();
                        for (int m = 0; m < missingChain.Count; m++)
                        {
                            Transform missingHost = missingChain[m];
                            Transform existingChild = curFbParent.Find(missingHost.name);
                            if (existingChild == null)
                            {
                                var bridge = new GameObject(missingHost.name);
                                bridge.transform.SetParent(curFbParent, false);
                                bridge.transform.localPosition = Vector3.zero;
                                bridge.transform.localRotation = Quaternion.identity;
                                bridge.transform.localScale = Vector3.one;
                                existingChild = bridge.transform;
                            }
                            hostToFb[missingHost] = existingChild;
                            curFbParent = existingChild;
                        }
                        fbBone.SetParent(curFbParent, worldPositionStays: true);
                    }
                }

                // 2. Rename fallback bone to exact host bone name (resolving any sibling collision safely)
                if (!string.Equals(fbBone.name, hostBone.name, StringComparison.Ordinal))
                {
                    Transform parent = fbBone.parent;
                    if (parent != null)
                    {
                        for (int c = 0; c < parent.childCount; c++)
                        {
                            Transform sib = parent.GetChild(c);
                            if (sib != fbBone && string.Equals(sib.name, hostBone.name, StringComparison.Ordinal))
                            {
                                sib.name = sib.name + "_OAS_Orig";
                            }
                        }
                    }
                    fbBone.name = hostBone.name;
                }
                aligned++;
            }

            return aligned;
        }

        private static int GetDepth(Transform tf, Transform root)
        {
            int depth = 0;
            Transform cur = tf;
            while (cur != null && cur != root && depth < 64)
            {
                depth++;
                cur = cur.parent;
            }
            return depth;
        }

        private static bool TryAttachModularAvatarMergeArmature(
            GameObject avatarRoot,
            GameObject fallbackRoot,
            Transform hostHips,
            Transform fbHips,
            out string targetPath)
        {
            targetPath = string.Empty;
            Type maType = ResolveMaMergeArmatureType();
            if (maType == null || avatarRoot == null || fallbackRoot == null || hostHips == null || fbHips == null)
            {
                return false;
            }

            // Prefer Armature -> Armature when both have an Armature wrapper above Hips; otherwise Hips -> Hips
            bool useArmatureWrapper =
                fbHips.parent != null && fbHips.parent != fallbackRoot.transform &&
                hostHips.parent != null && hostHips.parent != avatarRoot.transform;

            GameObject fbMergeRoot = useArmatureWrapper ? fbHips.parent.gameObject : fbHips.gameObject;
            GameObject hostMergeTarget = useArmatureWrapper ? hostHips.parent.gameObject : hostHips.gameObject;

            try
            {
                Component maComp = fbMergeRoot.AddComponent(maType);
                if (maComp == null)
                {
                    return false;
                }

                FieldInfo mergeTargetField = maType.GetField("mergeTarget", BindingFlags.Public | BindingFlags.Instance);
                if (mergeTargetField == null)
                {
                    UnityEngine.Object.DestroyImmediate(maComp);
                    return false;
                }

                object aor = mergeTargetField.GetValue(maComp);
                if (aor == null)
                {
                    aor = Activator.CreateInstance(mergeTargetField.FieldType);
                    mergeTargetField.SetValue(maComp, aor);
                }

                MethodInfo setMethod = mergeTargetField.FieldType.GetMethod(
                    "Set",
                    BindingFlags.Public | BindingFlags.Instance,
                    binder: null,
                    types: new[] { typeof(GameObject) },
                    modifiers: null);

                targetPath = AnimationUtility.CalculateTransformPath(hostMergeTarget.transform, avatarRoot.transform);
                if (setMethod != null)
                {
                    setMethod.Invoke(aor, new object[] { hostMergeTarget });
                }
                else
                {
                    FieldInfo refPathField = mergeTargetField.FieldType.GetField("referencePath", BindingFlags.Public | BindingFlags.Instance);
                    if (refPathField != null)
                    {
                        refPathField.SetValue(aor, targetPath);
                    }
                    else
                    {
                        UnityEngine.Object.DestroyImmediate(maComp);
                        return false;
                    }
                }

                SetStringFieldIfPresent(maType, maComp, "prefix", string.Empty);
                SetStringFieldIfPresent(maType, maComp, "suffix", string.Empty);
                SetBoolFieldIfPresent(maType, maComp, "mangleNames", true);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OpenAvatarShield] 挂载 ModularAvatarMergeArmature 失败，将回退至内置骨骼合并：{ex.Message}");
                return false;
            }
        }

        private static void SetStringFieldIfPresent(Type type, object instance, string fieldName, string value)
        {
            FieldInfo fi = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
            if (fi != null && fi.FieldType == typeof(string))
            {
                fi.SetValue(instance, value);
            }
        }

        private static void SetBoolFieldIfPresent(Type type, object instance, string fieldName, bool value)
        {
            FieldInfo fi = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
            if (fi != null && fi.FieldType == typeof(bool))
            {
                fi.SetValue(instance, value);
            }
        }

        /// <summary>
        /// Zero-dependency native Humanoid bone merger used when Modular Avatar is not installed.
        /// Remaps fallback SkinnedMeshRenderer bones + bindposes onto the host avatar's skeleton and
        /// reparents unmapped child bones (e.g. antennae, skirts) under their nearest mapped host ancestor.
        /// </summary>
        private static int MergeFallbackArmatureNative(
            BuildContext context,
            GameObject fallbackRoot,
            Dictionary<HumanBodyBones, Transform> hostBones,
            Dictionary<HumanBodyBones, Transform> fbBones)
        {
            var fbToHost = new Dictionary<Transform, Transform>();
            foreach (var kv in hostBones)
            {
                if (kv.Value != null && fbBones.TryGetValue(kv.Key, out Transform fbBone) && fbBone != null)
                {
                    if (!fbToHost.ContainsKey(fbBone))
                    {
                        fbToHost[fbBone] = kv.Value;
                    }
                }
            }

            if (fbToHost.Count == 0)
            {
                return 0;
            }

            // Reparent unmapped child bones (e.g. robot antenna) under their mapped host bone
            var allFbTransforms = fallbackRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allFbTransforms.Length; i++)
            {
                Transform tf = allFbTransforms[i];
                if (tf == null || tf == fallbackRoot.transform || fbToHost.ContainsKey(tf))
                {
                    continue;
                }
                if (tf.parent != null && fbToHost.TryGetValue(tf.parent, out Transform hostParent))
                {
                    tf.SetParent(hostParent, worldPositionStays: true);
                }
            }

            Transform hostHips = hostBones.TryGetValue(HumanBodyBones.Hips, out Transform hh) ? hh : null;
            var smrs = fallbackRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int s = 0; s < smrs.Length; s++)
            {
                SkinnedMeshRenderer smr = smrs[s];
                if (smr == null || smr.sharedMesh == null)
                {
                    continue;
                }

                Transform[] bones = smr.bones;
                if (bones == null || bones.Length == 0)
                {
                    continue;
                }

                Mesh clonedMesh = UnityEngine.Object.Instantiate(smr.sharedMesh);
                clonedMesh.name = smr.sharedMesh.name + "_OAS_FallbackMerged";
                Matrix4x4[] bindposes = clonedMesh.bindposes;
                bool hasBindposes = bindposes != null && bindposes.Length == bones.Length;
                Matrix4x4 smrLocalToWorld = smr.transform.localToWorldMatrix;

                var newBones = new Transform[bones.Length];
                for (int b = 0; b < bones.Length; b++)
                {
                    Transform origBone = bones[b];
                    if (origBone != null && fbToHost.TryGetValue(origBone, out Transform mappedHost))
                    {
                        newBones[b] = mappedHost;
                        if (hasBindposes)
                        {
                            bindposes[b] = mappedHost.worldToLocalMatrix * smrLocalToWorld;
                        }
                    }
                    else
                    {
                        newBones[b] = origBone;
                    }
                }

                if (hasBindposes)
                {
                    clonedMesh.bindposes = bindposes;
                }
                context.AssetSaver.SaveAsset(clonedMesh);
                smr.sharedMesh = clonedMesh;
                smr.bones = newBones;

                if (smr.rootBone != null && fbToHost.TryGetValue(smr.rootBone, out Transform mappedRoot))
                {
                    smr.rootBone = mappedRoot;
                }
                else if (hostHips != null)
                {
                    smr.rootBone = hostHips;
                }
            }

            return fbToHost.Count;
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
