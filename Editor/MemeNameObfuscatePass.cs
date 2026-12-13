using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Expanded meme string obfuscator ("棍木" mixed-token generator).
    /// Replaces non-preserved BlendShapes, non-bone GameObjects, Animator Layers/StateMachines/
    /// States/BlendTrees, local non-synced Animator parameters, and cloned asset names (Meshes,
    /// Materials, Textures, AnimationClips, AnimatorControllers, ExpressionParameters) while
    /// strictly preserving MMD BlendShapes, VRChat Viseme/Eyelid BlendShapes, MMD "Body",
    /// Humanoid & SkinnedMeshRenderer bones, AvatarMask paths, PhysBone/Contact/Expression/Menu/
    /// Built-in/OAS parameters, and proxy_* clips — with full curve & reference remapping.
    /// </summary>
    internal sealed class MemeNameObfuscatePass : Pass<MemeNameObfuscatePass>
    {
        public override string DisplayName => "OpenAvatarShield: Meme String Obfuscation (棍木模式)";

        private struct SplitMix64
        {
            private ulong _state;

            public SplitMix64(ulong seed)
            {
                _state = seed == 0UL ? 0x9E3779B97F4A7C15UL : seed;
            }

            public ulong NextU64()
            {
                ulong z = (_state += 0x9E3779B97F4A7C15UL);
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        internal sealed class MemeNameGenerator
        {
            private SplitMix64 _rng;
            private readonly string[] _tokens;
            private readonly int _tokenLength;
            private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);

            public MemeNameGenerator(ulong seed, string tokensCsv, int tokenLength)
            {
                _rng = new SplitMix64(seed);
                _tokens = ParseTokens(tokensCsv);
                _tokenLength = Mathf.Clamp(tokenLength, 4, 24);
            }

            public static string[] ParseTokens(string csv)
            {
                var list = new List<string>();
                if (!string.IsNullOrWhiteSpace(csv))
                {
                    foreach (string raw in csv.Split(','))
                    {
                        string t = raw.Trim();
                        if (!string.IsNullOrEmpty(t))
                        {
                            list.Add(t);
                        }
                    }
                }
                if (list.Count == 0)
                {
                    return new[] { "棍", "木", "棍木", "木棍" };
                }
                return list.ToArray();
            }

            public string NextUnique()
            {
                for (int attempt = 0; attempt < 128; attempt++)
                {
                    var sb = new StringBuilder(_tokenLength * 2);
                    for (int i = 0; i < _tokenLength; i++)
                    {
                        int idx = (int)(_rng.NextU64() % (ulong)_tokens.Length);
                        sb.Append(_tokens[idx]);
                    }
                    string cand = sb.ToString();
                    if (_used.Add(cand))
                    {
                        return cand;
                    }
                }

                string fallback = _tokens[0] + "_" + _used.Count;
                _used.Add(fallback);
                return fallback;
            }
        }

        protected override void Execute(BuildContext context)
        {
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null || !state.Options.enableMemeNameObfuscation)
            {
                return;
            }

            var options = state.Options;
            if (state.IsPlayMode && options.memeSkipInPlayMode)
            {
                Debug.Log("[OpenAvatarShield] 棍木混淆已在 Play Mode 下跳过（默认仅正式上传生效；取消勾选「Play Mode 跳过棍木混淆」可本地预览）。");
                return;
            }

            ulong seed = ((ulong)XteaCipher.Fnv1a32(state.EffectiveBlueprintId + "|" + options.memeTokensCsv) << 32)
                       ^ XteaCipher.Fnv1a32(options.memeTokensCsv + "|GUNMU")
                       ^ 0x47554E4D55UL;
            var gen = new MemeNameGenerator(seed, options.memeTokensCsv, options.memeNameTokenLength);

            var protectedBlendShapes = new HashSet<string>(StringComparer.Ordinal);
#if OAS_VRCSDK3_AVATARS
            var descriptor = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
            if (options.preserveBaseVisemeAndEyelidBlendShapes && descriptor != null)
            {
                foreach (string name in MmdAndBaseWhitelist.CollectDescriptorProtectedBlendShapes(descriptor))
                {
                    protectedBlendShapes.Add(name);
                }
            }
#endif

            var blendShapeMap = new Dictionary<(string relPath, string oldName), string>();
            var pathRemap = new Dictionary<string, string>(StringComparer.Ordinal);
            var paramRemap = new Dictionary<string, string>(StringComparer.Ordinal);

            // 1. BlendShapes (preserving MMD & Base Viseme/Eyelid)
            if (options.memeObfuscateBlendShapes)
            {
                ObfuscateBlendShapes(context, context.AvatarRootObject, options, protectedBlendShapes, gen, blendShapeMap, state);
            }

            // 2. Non-bone, non-Body GameObjects (preserving Humanoid + SMR bones + PhysBone roots + AvatarMask paths)
            if (options.memeObfuscateNonBoneObjects)
            {
                ObfuscateNonBoneObjects(context.AvatarRootObject, options, gen, pathRemap, state);
            }

            // 3. Playable Layer Controllers (deep-clone non-temporary controllers safely, obfuscate internals,
            //    local non-synced parameters, rewrite float + object-reference curves, rename clips/controllers/params)
            ProcessPlayableControllers(context, context.AvatarRootObject, options, state, gen, blendShapeMap, pathRemap, paramRemap);

            // 4. Rename cloned Mesh / Material / Encrypted Texture / ExpressionParameters asset names
            if (options.memeObfuscateAssetNames)
            {
                ObfuscateClonedAssetNames(context, state, gen);
            }
        }

        private static void ObfuscateBlendShapes(
            BuildContext context,
            GameObject avatarRoot,
            ShieldOptions options,
            HashSet<string> descriptorProtected,
            MemeNameGenerator gen,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            ShieldBuildContext state)
        {
            var smrs = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            foreach (var smr in smrs)
            {
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount == 0 || state.IsExcludedRenderer(smr))
                {
                    continue;
                }

                Mesh srcMesh = smr.sharedMesh;
                if (!srcMesh.isReadable)
                {
                    Debug.LogWarning(
                        $"[OpenAvatarShield] Skipping meme BlendShape rename on '{smr.name}': mesh '{srcMesh.name}' is not Read/Write enabled.");
                    continue;
                }

                int bsCount = srcMesh.blendShapeCount;
                string relPath = AnimationUtility.CalculateTransformPath(smr.transform, avatarRoot.transform);
                var newNames = new string[bsCount];
                int renamedOnMesh = 0;

                for (int i = 0; i < bsCount; i++)
                {
                    string oldName = srcMesh.GetBlendShapeName(i);
                    bool keep =
                        (options.preserveMmdBlendShapes && MmdAndBaseWhitelist.IsMmdBlendShape(oldName)) ||
                        (options.preserveBaseVisemeAndEyelidBlendShapes &&
                         (MmdAndBaseWhitelist.IsBaseVisemeOrEyelidName(oldName) || descriptorProtected.Contains(oldName)));

                    if (keep)
                    {
                        newNames[i] = oldName;
                    }
                    else
                    {
                        string nextName = gen.NextUnique();
                        newNames[i] = nextName;
                        blendShapeMap[(relPath, oldName)] = nextName;
                        renamedOnMesh++;
                        state.MemeRenamedBlendShapes++;
                    }
                }

                if (renamedOnMesh == 0)
                {
                    continue;
                }

                Mesh copy = UnityEngine.Object.Instantiate(srcMesh);
                copy.name = srcMesh.name;
                copy.ClearBlendShapes();

                int vc = srcMesh.vertexCount;
                var dv = new Vector3[vc];
                var dn = new Vector3[vc];
                var dt = new Vector3[vc];

                for (int i = 0; i < bsCount; i++)
                {
                    int frames = srcMesh.GetBlendShapeFrameCount(i);
                    for (int f = 0; f < frames; f++)
                    {
                        float w = srcMesh.GetBlendShapeFrameWeight(i, f);
                        srcMesh.GetBlendShapeFrameVertices(i, f, dv, dn, dt);
                        copy.AddBlendShapeFrame(newNames[i], w, dv, dn, dt);
                    }
                }

                context.AssetSaver.SaveAsset(copy);
                ObjectRegistry.RegisterReplacedObject(srcMesh, copy);
                smr.sharedMesh = copy;
            }
        }

        private static void ObfuscateNonBoneObjects(
            GameObject avatarRoot,
            ShieldOptions options,
            MemeNameGenerator gen,
            Dictionary<string, string> pathRemap,
            ShieldBuildContext state)
        {
            var protectedTransforms = new HashSet<Transform> { avatarRoot.transform };

            // 1. Protect all Humanoid bones and their ancestors
            var animator = avatarRoot.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
            {
                foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (bone == HumanBodyBones.LastBone) continue;
                    ProtectWithAncestors(protectedTransforms, animator.GetBoneTransform(bone), avatarRoot.transform);
                }
            }

            // 2. Protect ALL SkinnedMeshRenderer.bones and rootBone + ancestors (hair/skirt/ear PhysBone rigs)
            var smrs = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            for (int i = 0; i < smrs.Length; i++)
            {
                var smr = smrs[i];
                if (smr == null) continue;
                ProtectWithAncestors(protectedTransforms, smr.rootBone, avatarRoot.transform);
                var bones = smr.bones;
                if (bones != null)
                {
                    for (int b = 0; b < bones.Length; b++)
                    {
                        ProtectWithAncestors(protectedTransforms, bones[b], avatarRoot.transform);
                    }
                }
            }

            // 3. Protect VRCPhysBone rootTransform + ancestors via reflection
            var allComps = avatarRoot.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < allComps.Length; i++)
            {
                var comp = allComps[i];
                if (comp == null) continue;
                Type t = comp.GetType();
                if (string.Equals(t.Name, "VRCPhysBone", StringComparison.Ordinal) ||
                    (t.FullName != null && t.FullName.EndsWith(".VRCPhysBone", StringComparison.Ordinal)))
                {
                    ProtectWithAncestors(protectedTransforms, comp.transform, avatarRoot.transform);
                    Transform rootTf = MmdAndBaseWhitelist.ReadTransformMember(comp, "rootTransform");
                    ProtectWithAncestors(protectedTransforms, rootTf, avatarRoot.transform);
                }
            }

            // 4. Protect any Transform referenced by an AvatarMask in reachable Playable Layer controllers
            ProtectAvatarMaskPaths(avatarRoot, protectedTransforms);

            // 5. Protect fallback / progress bar subtrees completely (including renderers moved into Armature by MA)
            AddSubtreeTransforms(protectedTransforms, state.ActiveFallbackObject != null ? state.ActiveFallbackObject.transform : null);
            AddSubtreeTransforms(protectedTransforms, options.fallbackReplacementObject != null ? options.fallbackReplacementObject.transform : null);
            AddSubtreeTransforms(protectedTransforms, options.customProgressBarRenderer != null ? options.customProgressBarRenderer.transform : null);
            AddSubtreeTransforms(protectedTransforms, state.AutoCreatedProgressBarObject != null ? state.AutoCreatedProgressBarObject.transform : null);
            foreach (var fbRenderer in state.FallbackRenderers)
            {
                if (fbRenderer != null)
                {
                    ProtectWithAncestors(protectedTransforms, fbRenderer.transform, avatarRoot.transform);
                }
            }

            // Snapshot original paths before renaming
            var allTransforms = avatarRoot.GetComponentsInChildren<Transform>(includeInactive: true);
            var originalPaths = new Dictionary<Transform, string>(allTransforms.Length);
            foreach (var tf in allTransforms)
            {
                originalPaths[tf] = AnimationUtility.CalculateTransformPath(tf, avatarRoot.transform);
            }

            foreach (var tf in allTransforms)
            {
                if (protectedTransforms.Contains(tf))
                {
                    continue;
                }
                if (options.preserveMmdBodyObject && string.Equals(tf.name, "Body", StringComparison.Ordinal))
                {
                    continue;
                }

                tf.name = gen.NextUnique();
                state.MemeRenamedObjects++;
            }

            foreach (var tf in allTransforms)
            {
                string oldPath = originalPaths[tf];
                string newPath = AnimationUtility.CalculateTransformPath(tf, avatarRoot.transform);
                if (!string.Equals(oldPath, newPath, StringComparison.Ordinal))
                {
                    pathRemap[oldPath] = newPath;
                }
            }
        }

        private static void ProtectWithAncestors(HashSet<Transform> set, Transform tf, Transform root)
        {
            while (tf != null && tf != root)
            {
                set.Add(tf);
                tf = tf.parent;
            }
        }

        private static void ProtectAvatarMaskPaths(GameObject avatarRoot, HashSet<Transform> protectedTransforms)
        {
#if OAS_VRCSDK3_AVATARS
            var descriptor = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null)
            {
                return;
            }

            var maskPaths = new HashSet<string>(StringComparer.Ordinal);
            CollectMaskPathsFromLayers(descriptor.baseAnimationLayers, maskPaths);
            CollectMaskPathsFromLayers(descriptor.specialAnimationLayers, maskPaths);

            if (maskPaths.Count == 0)
            {
                return;
            }

            foreach (string path in maskPaths)
            {
                if (string.IsNullOrEmpty(path)) continue;
                Transform found = avatarRoot.transform.Find(path);
                ProtectWithAncestors(protectedTransforms, found, avatarRoot.transform);
            }
#endif
        }

#if OAS_VRCSDK3_AVATARS
        private static void CollectMaskPathsFromLayers(
            VRCAvatarDescriptor.CustomAnimLayer[] animLayers,
            HashSet<string> outPaths)
        {
            if (animLayers == null) return;
            for (int i = 0; i < animLayers.Length; i++)
            {
                if (animLayers[i].isDefault || !(animLayers[i].animatorController is AnimatorController ctrl))
                {
                    continue;
                }
                var layers = ctrl.layers;
                if (layers == null) continue;
                for (int l = 0; l < layers.Length; l++)
                {
                    AvatarMask mask = layers[l].avatarMask;
                    if (mask == null) continue;
                    int count = mask.transformCount;
                    for (int k = 0; k < count; k++)
                    {
                        string p = mask.GetTransformPath(k);
                        if (!string.IsNullOrEmpty(p))
                        {
                            outPaths.Add(p);
                        }
                    }
                }
            }
        }
#endif

        private static void AddSubtreeTransforms(HashSet<Transform> set, Transform root)
        {
            if (root == null) return;
            foreach (var tf in root.GetComponentsInChildren<Transform>(includeInactive: true))
            {
                if (tf != null)
                {
                    set.Add(tf);
                }
            }
        }

        private static void ProcessPlayableControllers(
            BuildContext context,
            GameObject avatarRoot,
            ShieldOptions options,
            ShieldBuildContext state,
            MemeNameGenerator gen,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            Dictionary<string, string> pathRemap,
            Dictionary<string, string> paramRemap)
        {
#if OAS_VRCSDK3_AVATARS
            var descriptor = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null)
            {
                return;
            }

            // Build protected parameter whitelist
            var protectedParams = new HashSet<string>(MmdAndBaseWhitelist.BuiltInVrcParameters, StringComparer.Ordinal);
            foreach (string p in MmdAndBaseWhitelist.CollectDescriptorProtectedParameters(descriptor))
            {
                protectedParams.Add(p);
            }
            foreach (string p in MmdAndBaseWhitelist.CollectDynamicsProtectedParameters(avatarRoot))
            {
                protectedParams.Add(p);
            }

            string oscPrefix = state.ResolvedOscParamPrefix ?? "OAS_K_";

            // Collect and ensure deep-temporary clones for all active playable controllers
            var clonedMap = new Dictionary<AnimatorController, AnimatorController>();
            var uniqueControllers = new List<AnimatorController>();

            var baseLayers = descriptor.baseAnimationLayers;
            if (baseLayers != null)
            {
                for (int i = 0; i < baseLayers.Length; i++)
                {
                    if (baseLayers[i].isDefault || !(baseLayers[i].animatorController is AnimatorController ctrl))
                    {
                        continue;
                    }
                    AnimatorController safeCtrl = GetOrDeepCloneController(context, ctrl, clonedMap);
                    baseLayers[i].animatorController = safeCtrl;
                    if (!uniqueControllers.Contains(safeCtrl))
                    {
                        uniqueControllers.Add(safeCtrl);
                    }
                }
                descriptor.baseAnimationLayers = baseLayers;
            }

            var specialLayers = descriptor.specialAnimationLayers;
            if (specialLayers != null)
            {
                for (int i = 0; i < specialLayers.Length; i++)
                {
                    if (specialLayers[i].isDefault || !(specialLayers[i].animatorController is AnimatorController ctrl))
                    {
                        continue;
                    }
                    AnimatorController safeCtrl = GetOrDeepCloneController(context, ctrl, clonedMap);
                    specialLayers[i].animatorController = safeCtrl;
                    if (!uniqueControllers.Contains(safeCtrl))
                    {
                        uniqueControllers.Add(safeCtrl);
                    }
                }
                descriptor.specialAnimationLayers = specialLayers;
            }

            // Build global local parameter rename table across all controllers
            if (options.memeObfuscateLocalParameters)
            {
                for (int c = 0; c < uniqueControllers.Count; c++)
                {
                    var ctrl = uniqueControllers[c];
                    var ps = ctrl.parameters;
                    if (ps == null) continue;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        string pname = ps[i].name;
                        if (string.IsNullOrEmpty(pname) ||
                            protectedParams.Contains(pname) ||
                            pname.StartsWith("OAS_", StringComparison.Ordinal) ||
                            pname.StartsWith(oscPrefix, StringComparison.Ordinal))
                        {
                            continue;
                        }
                        if (!paramRemap.ContainsKey(pname))
                        {
                            paramRemap[pname] = gen.NextUnique();
                            state.MemeRenamedParameters++;
                        }
                    }
                }
            }

            // Apply parameter remap, Animator internals rename, and clip curve/name rewrite
            var visitedClips = new HashSet<AnimationClip>();
            var visitedBlendTrees = new HashSet<BlendTree>();
            var visitedStateMachines = new HashSet<AnimatorStateMachine>();

            for (int c = 0; c < uniqueControllers.Count; c++)
            {
                var ctrl = uniqueControllers[c];
                if (!context.IsTemporaryAsset(ctrl))
                {
                    continue;
                }

                if (paramRemap.Count > 0)
                {
                    var ps = ctrl.parameters;
                    bool changed = false;
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (paramRemap.TryGetValue(ps[i].name, out string mapped))
                        {
                            ps[i].name = mapped;
                            changed = true;
                        }
                    }
                    if (changed)
                    {
                        ctrl.parameters = ps;
                    }
                }

                var layers = ctrl.layers;
                bool layersChanged = false;
                for (int i = 0; i < layers.Length; i++)
                {
                    if (options.memeObfuscateAnimatorInternals)
                    {
                        layers[i].name = gen.NextUnique();
                        state.MemeRenamedAnimatorItems++;
                        layersChanged = true;
                    }
                    if (layers[i].syncedLayerIndex < 0 && layers[i].stateMachine != null)
                    {
                        ProcessStateMachine(
                            context,
                            layers[i].stateMachine,
                            options,
                            state,
                            gen,
                            paramRemap,
                            visitedStateMachines,
                            visitedBlendTrees,
                            visitedClips,
                            blendShapeMap,
                            pathRemap);
                    }
                }
                if (layersChanged)
                {
                    ctrl.layers = layers;
                }

                if (options.memeObfuscateAssetNames)
                {
                    ctrl.name = gen.NextUnique();
                    state.MemeRenamedAssets++;
                }
            }
#endif
        }

        private static AnimatorController GetOrDeepCloneController(
            BuildContext context,
            AnimatorController src,
            Dictionary<AnimatorController, AnimatorController> cache)
        {
            if (cache.TryGetValue(src, out AnimatorController cached))
            {
                return cached;
            }

            if (IsControllerFullyTemporary(context, src))
            {
                cache[src] = src;
                return src;
            }

            AnimatorController cloned = DeepCloneController(context, src);
            cache[src] = cloned;
            return cloned;
        }

        private static bool IsControllerFullyTemporary(BuildContext context, AnimatorController ctrl)
        {
            if (ctrl == null || !context.IsTemporaryAsset(ctrl))
            {
                return false;
            }
            var layers = ctrl.layers;
            if (layers == null)
            {
                return true;
            }
            var visited = new HashSet<AnimatorStateMachine>();
            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].syncedLayerIndex >= 0) continue;
                if (!IsStateMachineFullyTemporary(context, layers[i].stateMachine, visited))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsStateMachineFullyTemporary(
            BuildContext context,
            AnimatorStateMachine sm,
            HashSet<AnimatorStateMachine> visited)
        {
            if (sm == null || !visited.Add(sm))
            {
                return true;
            }
            if (!context.IsTemporaryAsset(sm))
            {
                return false;
            }
            var states = sm.states;
            for (int i = 0; i < states.Length; i++)
            {
                var st = states[i].state;
                if (st == null) continue;
                if (!context.IsTemporaryAsset(st))
                {
                    return false;
                }
                if (!IsMotionFullyTemporary(context, st.motion))
                {
                    return false;
                }
            }
            var subs = sm.stateMachines;
            for (int i = 0; i < subs.Length; i++)
            {
                if (!IsStateMachineFullyTemporary(context, subs[i].stateMachine, visited))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsMotionFullyTemporary(BuildContext context, Motion motion)
        {
            if (motion == null) return true;
            if (motion is AnimationClip clip)
            {
                if (clip.name.StartsWith("proxy_", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                return context.IsTemporaryAsset(clip);
            }
            if (motion is BlendTree bt)
            {
                if (!context.IsTemporaryAsset(bt))
                {
                    return false;
                }
                var children = bt.children;
                for (int i = 0; i < children.Length; i++)
                {
                    if (!IsMotionFullyTemporary(context, children[i].motion))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static AnimatorController DeepCloneController(BuildContext context, AnimatorController src)
        {
            var dst = new AnimatorController { name = src.name + "_OAS_Meme" };
            context.AssetSaver.SaveAsset(dst);
            ObjectRegistry.RegisterReplacedObject(src, dst);

            var srcParams = src.parameters;
            if (srcParams != null)
            {
                var copiedParams = new AnimatorControllerParameter[srcParams.Length];
                for (int i = 0; i < srcParams.Length; i++)
                {
                    copiedParams[i] = new AnimatorControllerParameter
                    {
                        name = srcParams[i].name,
                        type = srcParams[i].type,
                        defaultBool = srcParams[i].defaultBool,
                        defaultFloat = srcParams[i].defaultFloat,
                        defaultInt = srcParams[i].defaultInt
                    };
                }
                dst.parameters = copiedParams;
            }

            var clipMap = new Dictionary<AnimationClip, AnimationClip>();
            var btMap = new Dictionary<BlendTree, BlendTree>();
            var srcLayers = src.layers;
            var dstLayers = new AnimatorControllerLayer[srcLayers.Length];

            for (int i = 0; i < srcLayers.Length; i++)
            {
                var sl = srcLayers[i];
                var dl = new AnimatorControllerLayer
                {
                    name = sl.name,
                    avatarMask = sl.avatarMask,
                    blendingMode = sl.blendingMode,
                    defaultWeight = sl.defaultWeight,
                    iKPass = sl.iKPass,
                    syncedLayerAffectsTiming = sl.syncedLayerAffectsTiming,
                    syncedLayerIndex = sl.syncedLayerIndex
                };

                if (sl.syncedLayerIndex < 0 && sl.stateMachine != null)
                {
                    var smMap = new Dictionary<AnimatorStateMachine, AnimatorStateMachine>();
                    var stateMap = new Dictionary<AnimatorState, AnimatorState>();
                    dl.stateMachine = CloneStateMachineRecursive(context, sl.stateMachine, smMap, stateMap, clipMap, btMap);
                    WireTransitionsRecursive(context, sl.stateMachine, smMap, stateMap);
                }

                dstLayers[i] = dl;
            }

            dst.layers = dstLayers;
            return dst;
        }

        private static AnimatorStateMachine CloneStateMachineRecursive(
            BuildContext context,
            AnimatorStateMachine src,
            Dictionary<AnimatorStateMachine, AnimatorStateMachine> smMap,
            Dictionary<AnimatorState, AnimatorState> stateMap,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            Dictionary<BlendTree, BlendTree> btMap)
        {
            if (smMap.TryGetValue(src, out AnimatorStateMachine existing))
            {
                return existing;
            }

            var dst = new AnimatorStateMachine
            {
                name = src.name,
                anyStatePosition = src.anyStatePosition,
                entryPosition = src.entryPosition,
                exitPosition = src.exitPosition,
                parentStateMachinePosition = src.parentStateMachinePosition
            };
            context.AssetSaver.SaveAsset(dst);
            smMap[src] = dst;

            CloneBehaviours(src.behaviours, t => dst.AddStateMachineBehaviour(t));

            var srcStates = src.states;
            for (int i = 0; i < srcStates.Length; i++)
            {
                var oldSt = srcStates[i].state;
                if (oldSt == null) continue;
                var newSt = dst.AddState(oldSt.name, srcStates[i].position);
                context.AssetSaver.SaveAsset(newSt);
                newSt.tag = oldSt.tag;
                newSt.speed = oldSt.speed;
                newSt.speedParameterActive = oldSt.speedParameterActive;
                newSt.speedParameter = oldSt.speedParameter;
                newSt.cycleOffset = oldSt.cycleOffset;
                newSt.cycleOffsetParameterActive = oldSt.cycleOffsetParameterActive;
                newSt.cycleOffsetParameter = oldSt.cycleOffsetParameter;
                newSt.mirror = oldSt.mirror;
                newSt.mirrorParameterActive = oldSt.mirrorParameterActive;
                newSt.mirrorParameter = oldSt.mirrorParameter;
                newSt.timeParameterActive = oldSt.timeParameterActive;
                newSt.timeParameter = oldSt.timeParameter;
                newSt.iKOnFeet = oldSt.iKOnFeet;
                newSt.writeDefaultValues = oldSt.writeDefaultValues;
                newSt.motion = CloneMotion(context, oldSt.motion, clipMap, btMap);
                CloneBehaviours(oldSt.behaviours, t => newSt.AddStateMachineBehaviour(t));
                stateMap[oldSt] = newSt;
            }

            var srcSubs = src.stateMachines;
            for (int i = 0; i < srcSubs.Length; i++)
            {
                var oldSub = srcSubs[i].stateMachine;
                if (oldSub == null) continue;
                var newSub = CloneStateMachineRecursive(context, oldSub, smMap, stateMap, clipMap, btMap);
                dst.AddStateMachine(newSub, srcSubs[i].position);
            }

            if (src.defaultState != null && stateMap.TryGetValue(src.defaultState, out AnimatorState mappedDef))
            {
                dst.defaultState = mappedDef;
            }

            return dst;
        }

        private static void WireTransitionsRecursive(
            BuildContext context,
            AnimatorStateMachine src,
            Dictionary<AnimatorStateMachine, AnimatorStateMachine> smMap,
            Dictionary<AnimatorState, AnimatorState> stateMap)
        {
            if (!smMap.TryGetValue(src, out AnimatorStateMachine dst))
            {
                return;
            }

            var srcStates = src.states;
            for (int i = 0; i < srcStates.Length; i++)
            {
                var oldSt = srcStates[i].state;
                if (oldSt == null || !stateMap.TryGetValue(oldSt, out AnimatorState newSt)) continue;
                var trs = oldSt.transitions;
                for (int t = 0; t < trs.Length; t++)
                {
                    var oldTr = trs[t];
                    if (oldTr == null) continue;
                    AnimatorStateTransition newTr;
                    if (oldTr.isExit)
                    {
                        newTr = newSt.AddExitTransition();
                    }
                    else if (oldTr.destinationState != null && stateMap.TryGetValue(oldTr.destinationState, out AnimatorState dSt))
                    {
                        newTr = newSt.AddTransition(dSt);
                    }
                    else if (oldTr.destinationStateMachine != null && smMap.TryGetValue(oldTr.destinationStateMachine, out AnimatorStateMachine dSm))
                    {
                        newTr = newSt.AddTransition(dSm);
                    }
                    else
                    {
                        continue;
                    }
                    context.AssetSaver.SaveAsset(newTr);
                    CopyStateTransitionProps(oldTr, newTr);
                }
            }

            var anyTrs = src.anyStateTransitions;
            for (int t = 0; t < anyTrs.Length; t++)
            {
                var oldTr = anyTrs[t];
                if (oldTr == null) continue;
                AnimatorStateTransition newTr;
                if (oldTr.destinationState != null && stateMap.TryGetValue(oldTr.destinationState, out AnimatorState dSt))
                {
                    newTr = dst.AddAnyStateTransition(dSt);
                }
                else if (oldTr.destinationStateMachine != null && smMap.TryGetValue(oldTr.destinationStateMachine, out AnimatorStateMachine dSm))
                {
                    newTr = dst.AddAnyStateTransition(dSm);
                }
                else
                {
                    continue;
                }
                context.AssetSaver.SaveAsset(newTr);
                CopyStateTransitionProps(oldTr, newTr);
            }

            var entryTrs = src.entryTransitions;
            for (int t = 0; t < entryTrs.Length; t++)
            {
                var oldTr = entryTrs[t];
                if (oldTr == null) continue;
                AnimatorTransition newTr;
                if (oldTr.destinationState != null && stateMap.TryGetValue(oldTr.destinationState, out AnimatorState dSt))
                {
                    newTr = dst.AddEntryTransition(dSt);
                }
                else if (oldTr.destinationStateMachine != null && smMap.TryGetValue(oldTr.destinationStateMachine, out AnimatorStateMachine dSm))
                {
                    newTr = dst.AddEntryTransition(dSm);
                }
                else
                {
                    continue;
                }
                context.AssetSaver.SaveAsset(newTr);
                CopyBaseTransitionProps(oldTr, newTr);
            }

            var srcSubs = src.stateMachines;
            for (int i = 0; i < srcSubs.Length; i++)
            {
                var oldSub = srcSubs[i].stateMachine;
                if (oldSub == null || !smMap.TryGetValue(oldSub, out AnimatorStateMachine newSub)) continue;

                var smTrs = src.GetStateMachineTransitions(oldSub);
                for (int t = 0; t < smTrs.Length; t++)
                {
                    var oldTr = smTrs[t];
                    if (oldTr == null) continue;
                    AnimatorTransition newTr;
                    if (oldTr.isExit)
                    {
                        newTr = dst.AddStateMachineExitTransition(newSub);
                    }
                    else if (oldTr.destinationState != null && stateMap.TryGetValue(oldTr.destinationState, out AnimatorState dSt))
                    {
                        newTr = dst.AddStateMachineTransition(newSub, dSt);
                    }
                    else if (oldTr.destinationStateMachine != null && smMap.TryGetValue(oldTr.destinationStateMachine, out AnimatorStateMachine dSm))
                    {
                        newTr = dst.AddStateMachineTransition(newSub, dSm);
                    }
                    else
                    {
                        continue;
                    }
                    context.AssetSaver.SaveAsset(newTr);
                    CopyBaseTransitionProps(oldTr, newTr);
                }

                WireTransitionsRecursive(context, oldSub, smMap, stateMap);
            }
        }

        private static void CopyBaseTransitionProps(AnimatorTransitionBase src, AnimatorTransitionBase dst)
        {
            dst.mute = src.mute;
            dst.solo = src.solo;
            var conds = src.conditions;
            if (conds != null)
            {
                for (int i = 0; i < conds.Length; i++)
                {
                    dst.AddCondition(conds[i].mode, conds[i].threshold, conds[i].parameter);
                }
            }
        }

        private static void CopyStateTransitionProps(AnimatorStateTransition src, AnimatorStateTransition dst)
        {
            CopyBaseTransitionProps(src, dst);
            dst.hasExitTime = src.hasExitTime;
            dst.exitTime = src.exitTime;
            dst.hasFixedDuration = src.hasFixedDuration;
            dst.duration = src.duration;
            dst.offset = src.offset;
            dst.interruptionSource = src.interruptionSource;
            dst.orderedInterruption = src.orderedInterruption;
            dst.canTransitionToSelf = src.canTransitionToSelf;
        }

        private static void CloneBehaviours(StateMachineBehaviour[] srcBehaviours, Func<Type, StateMachineBehaviour> addFn)
        {
            if (srcBehaviours == null) return;
            for (int i = 0; i < srcBehaviours.Length; i++)
            {
                var oldB = srcBehaviours[i];
                if (oldB == null) continue;
                var newB = addFn(oldB.GetType());
                if (newB != null)
                {
                    EditorUtility.CopySerialized(oldB, newB);
                }
            }
        }

        private static Motion CloneMotion(
            BuildContext context,
            Motion motion,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            Dictionary<BlendTree, BlendTree> btMap)
        {
            if (motion == null) return null;

            if (motion is AnimationClip clip)
            {
                if (clip.name.StartsWith("proxy_", StringComparison.OrdinalIgnoreCase))
                {
                    return clip;
                }
                if (clipMap.TryGetValue(clip, out AnimationClip mappedClip))
                {
                    return mappedClip;
                }
                if (context.IsTemporaryAsset(clip))
                {
                    clipMap[clip] = clip;
                    return clip;
                }
                AnimationClip copy = UnityEngine.Object.Instantiate(clip);
                copy.name = clip.name;
                context.AssetSaver.SaveAsset(copy);
                ObjectRegistry.RegisterReplacedObject(clip, copy);
                clipMap[clip] = copy;
                return copy;
            }

            if (motion is BlendTree bt)
            {
                if (btMap.TryGetValue(bt, out BlendTree mappedBt))
                {
                    return mappedBt;
                }
                BlendTree copy = context.IsTemporaryAsset(bt) ? bt : UnityEngine.Object.Instantiate(bt);
                if (copy != bt)
                {
                    copy.name = bt.name;
                    context.AssetSaver.SaveAsset(copy);
                }
                btMap[bt] = copy;

                var children = copy.children;
                bool changed = false;
                for (int i = 0; i < children.Length; i++)
                {
                    Motion clonedChild = CloneMotion(context, children[i].motion, clipMap, btMap);
                    if (clonedChild != children[i].motion)
                    {
                        children[i].motion = clonedChild;
                        changed = true;
                    }
                }
                if (changed)
                {
                    copy.children = children;
                }
                return copy;
            }

            return motion;
        }

        private static void ProcessStateMachine(
            BuildContext context,
            AnimatorStateMachine sm,
            ShieldOptions options,
            ShieldBuildContext state,
            MemeNameGenerator gen,
            Dictionary<string, string> paramRemap,
            HashSet<AnimatorStateMachine> visitedSm,
            HashSet<BlendTree> visitedBt,
            HashSet<AnimationClip> visitedClips,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            Dictionary<string, string> pathRemap)
        {
            if (sm == null || !visitedSm.Add(sm) || !context.IsTemporaryAsset(sm))
            {
                return;
            }

            if (options.memeObfuscateAnimatorInternals)
            {
                sm.name = gen.NextUnique();
                state.MemeRenamedAnimatorItems++;
            }

            if (paramRemap.Count > 0)
            {
                RemapBehaviours(sm.behaviours, paramRemap);
                RemapTransitions(sm.anyStateTransitions, paramRemap);
                RemapTransitions(sm.entryTransitions, paramRemap);
            }

            var states = sm.states;
            for (int i = 0; i < states.Length; i++)
            {
                var st = states[i].state;
                if (st == null || !context.IsTemporaryAsset(st)) continue;

                if (options.memeObfuscateAnimatorInternals)
                {
                    st.name = gen.NextUnique();
                    state.MemeRenamedAnimatorItems++;
                }

                if (paramRemap.Count > 0)
                {
                    if (!string.IsNullOrEmpty(st.timeParameter) && paramRemap.TryGetValue(st.timeParameter, out string tp)) st.timeParameter = tp;
                    if (!string.IsNullOrEmpty(st.speedParameter) && paramRemap.TryGetValue(st.speedParameter, out string sp)) st.speedParameter = sp;
                    if (!string.IsNullOrEmpty(st.mirrorParameter) && paramRemap.TryGetValue(st.mirrorParameter, out string mp)) st.mirrorParameter = mp;
                    if (!string.IsNullOrEmpty(st.cycleOffsetParameter) && paramRemap.TryGetValue(st.cycleOffsetParameter, out string cp)) st.cycleOffsetParameter = cp;
                    RemapTransitions(st.transitions, paramRemap);
                    RemapBehaviours(st.behaviours, paramRemap);
                }

                ProcessMotion(context, st.motion, options, state, gen, paramRemap, visitedBt, visitedClips, blendShapeMap, pathRemap);
            }

            var subs = sm.stateMachines;
            for (int i = 0; i < subs.Length; i++)
            {
                var sub = subs[i].stateMachine;
                if (sub == null) continue;
                if (paramRemap.Count > 0)
                {
                    RemapTransitions(sm.GetStateMachineTransitions(sub), paramRemap);
                }
                ProcessStateMachine(context, sub, options, state, gen, paramRemap, visitedSm, visitedBt, visitedClips, blendShapeMap, pathRemap);
            }
        }

        private static void ProcessMotion(
            BuildContext context,
            Motion motion,
            ShieldOptions options,
            ShieldBuildContext state,
            MemeNameGenerator gen,
            Dictionary<string, string> paramRemap,
            HashSet<BlendTree> visitedBt,
            HashSet<AnimationClip> visitedClips,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            Dictionary<string, string> pathRemap)
        {
            if (motion == null) return;

            if (motion is AnimationClip clip)
            {
                if (!visitedClips.Add(clip) || !context.IsTemporaryAsset(clip))
                {
                    return;
                }
                if (clip.name.StartsWith("proxy_", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                if (blendShapeMap.Count > 0 || pathRemap.Count > 0 || paramRemap.Count > 0)
                {
                    RewriteClip(clip, blendShapeMap, pathRemap, paramRemap);
                }
                if (options.memeObfuscateAssetNames)
                {
                    clip.name = gen.NextUnique();
                    state.MemeRenamedAssets++;
                }
                return;
            }

            if (motion is BlendTree bt)
            {
                if (!visitedBt.Add(bt) || !context.IsTemporaryAsset(bt))
                {
                    return;
                }
                if (options.memeObfuscateAnimatorInternals)
                {
                    bt.name = gen.NextUnique();
                    state.MemeRenamedAnimatorItems++;
                }
                if (paramRemap.Count > 0)
                {
                    if (!string.IsNullOrEmpty(bt.blendParameter) && paramRemap.TryGetValue(bt.blendParameter, out string bp1)) bt.blendParameter = bp1;
                    if (!string.IsNullOrEmpty(bt.blendParameterY) && paramRemap.TryGetValue(bt.blendParameterY, out string bp2)) bt.blendParameterY = bp2;
                }

                var children = bt.children;
                bool childrenChanged = false;
                for (int i = 0; i < children.Length; i++)
                {
                    if (paramRemap.Count > 0 && !string.IsNullOrEmpty(children[i].directBlendParameter) &&
                        paramRemap.TryGetValue(children[i].directBlendParameter, out string dp))
                    {
                        children[i].directBlendParameter = dp;
                        childrenChanged = true;
                    }
                    ProcessMotion(context, children[i].motion, options, state, gen, paramRemap, visitedBt, visitedClips, blendShapeMap, pathRemap);
                }
                if (childrenChanged)
                {
                    bt.children = children;
                }
            }
        }

        private static void RemapTransitions(AnimatorTransitionBase[] transitions, Dictionary<string, string> paramRemap)
        {
            if (transitions == null || paramRemap.Count == 0) return;
            for (int i = 0; i < transitions.Length; i++)
            {
                var tr = transitions[i];
                if (tr == null) continue;
                var conds = tr.conditions;
                bool changed = false;
                for (int c = 0; c < conds.Length; c++)
                {
                    if (paramRemap.TryGetValue(conds[c].parameter, out string mapped))
                    {
                        conds[c].parameter = mapped;
                        changed = true;
                    }
                }
                if (changed)
                {
                    tr.conditions = conds;
                }
            }
        }

        private static void RemapBehaviours(StateMachineBehaviour[] behaviours, Dictionary<string, string> paramRemap)
        {
            if (behaviours == null || paramRemap.Count == 0) return;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            for (int i = 0; i < behaviours.Length; i++)
            {
                var b = behaviours[i];
                if (b == null) continue;
                Type bt = b.GetType();
                if (!string.Equals(bt.Name, "VRCAvatarParameterDriver", StringComparison.Ordinal))
                {
                    continue;
                }
                FieldInfo paramsField = bt.GetField("parameters", flags);
                if (paramsField == null) continue;
                var listObj = paramsField.GetValue(b) as System.Collections.IList;
                if (listObj == null) continue;
                for (int k = 0; k < listObj.Count; k++)
                {
                    object item = listObj[k];
                    if (item == null) continue;
                    Type it = item.GetType();
                    RemapStringField(item, it, "name", paramRemap);
                    RemapStringField(item, it, "source", paramRemap);
                    RemapStringField(item, it, "sourceParam", paramRemap);
                }
            }
        }

        private static void RemapStringField(object obj, Type type, string fieldName, Dictionary<string, string> remap)
        {
            FieldInfo fi = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (fi != null && fi.FieldType == typeof(string))
            {
                string val = fi.GetValue(obj) as string;
                if (!string.IsNullOrEmpty(val) && remap.TryGetValue(val, out string mapped))
                {
                    fi.SetValue(obj, mapped);
                }
            }
        }

        private static void RewriteClip(
            AnimationClip clip,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            Dictionary<string, string> pathRemap,
            Dictionary<string, string> paramRemap)
        {
            // 1. Float curves (Transform paths, BlendShapes, AAP Animator parameters)
            var bindings = AnimationUtility.GetCurveBindings(clip);
            var updates = new List<(EditorCurveBinding oldB, EditorCurveBinding newB, AnimationCurve curve)>();

            foreach (var b in bindings)
            {
                string newPath = pathRemap.TryGetValue(b.path, out string mappedPath) ? mappedPath : b.path;
                string newProp = b.propertyName;

                if (b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                {
                    string oldBs = b.propertyName.Substring("blendShape.".Length);
                    if (blendShapeMap.TryGetValue((b.path, oldBs), out string mappedBs))
                    {
                        newProp = "blendShape." + mappedBs;
                    }
                }
                else if (string.IsNullOrEmpty(b.path) && b.type == typeof(Animator) &&
                         paramRemap.TryGetValue(b.propertyName, out string mappedParam))
                {
                    newProp = mappedParam;
                }

                if (!string.Equals(newPath, b.path, StringComparison.Ordinal) ||
                    !string.Equals(newProp, b.propertyName, StringComparison.Ordinal))
                {
                    var curve = AnimationUtility.GetEditorCurve(clip, b);
                    var nb = b;
                    nb.path = newPath;
                    nb.propertyName = newProp;
                    updates.Add((b, nb, curve));
                }
            }

            foreach (var u in updates)
            {
                AnimationUtility.SetEditorCurve(clip, u.oldB, null);
                AnimationUtility.SetEditorCurve(clip, u.newB, u.curve);
            }

            // 2. Object reference curves (e.g., material / texture / sprite swap animations on renamed GameObjects)
            if (pathRemap.Count > 0)
            {
                var objBindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
                var objUpdates = new List<(EditorCurveBinding oldB, EditorCurveBinding newB, ObjectReferenceKeyframe[] keys)>();

                foreach (var b in objBindings)
                {
                    if (pathRemap.TryGetValue(b.path, out string mappedPath) &&
                        !string.Equals(mappedPath, b.path, StringComparison.Ordinal))
                    {
                        var keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
                        var nb = b;
                        nb.path = mappedPath;
                        objUpdates.Add((b, nb, keys));
                    }
                }

                foreach (var u in objUpdates)
                {
                    AnimationUtility.SetObjectReferenceCurve(clip, u.oldB, null);
                    AnimationUtility.SetObjectReferenceCurve(clip, u.newB, u.keys);
                }
            }
        }

        private static void ObfuscateClonedAssetNames(BuildContext context, ShieldBuildContext state, MemeNameGenerator gen)
        {
            var renamed = new HashSet<UnityEngine.Object>();

            foreach (var mat in state.AllClonedMaterials)
            {
                if (mat != null && renamed.Add(mat) && context.IsTemporaryAsset(mat))
                {
                    mat.name = gen.NextUnique();
                    state.MemeRenamedAssets++;
                }
            }

            foreach (var tex in state.EncryptedTextures)
            {
                if (tex != null && renamed.Add(tex) && context.IsTemporaryAsset(tex))
                {
                    tex.name = gen.NextUnique();
                    state.MemeRenamedAssets++;
                }
            }

            foreach (var r in state.ProtectedRenderers)
            {
                if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null &&
                    renamed.Add(smr.sharedMesh) && context.IsTemporaryAsset(smr.sharedMesh))
                {
                    smr.sharedMesh.name = gen.NextUnique();
                    state.MemeRenamedAssets++;
                }
                else if (r is MeshRenderer mr)
                {
                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null &&
                        renamed.Add(mf.sharedMesh) && context.IsTemporaryAsset(mf.sharedMesh))
                    {
                        mf.sharedMesh.name = gen.NextUnique();
                        state.MemeRenamedAssets++;
                    }
                }
            }

#if OAS_VRCSDK3_AVATARS
            var descriptor = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
            if (descriptor != null && descriptor.expressionParameters != null &&
                renamed.Add(descriptor.expressionParameters) && context.IsTemporaryAsset(descriptor.expressionParameters))
            {
                descriptor.expressionParameters.name = gen.NextUnique();
                state.MemeRenamedAssets++;
            }
#endif
        }
    }
}
