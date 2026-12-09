using System;
using System.Collections.Generic;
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
    /// Fun/meme string obfuscator ("棍木" mixed-token generator).
    /// Replaces non-preserved BlendShapes, non-bone GameObjects, and cloned asset names with
    /// unique mixed meme strings while strictly preserving MMD BlendShapes, VRChat Base Viseme
    /// and Eyelid BlendShapes, MMD "Body", and Humanoid bones — and remapping AnimationClip curves.
    /// </summary>
    internal sealed class MemeNameObfuscatePass : Pass<MemeNameObfuscatePass>
    {
        public override string DisplayName => "OpenAvatarShield: Meme String Obfuscation (棍木模式)";

        internal sealed class MemeNameGenerator
        {
            private KeyDerivation.SplitMix64 _rng;
            private readonly string[] _tokens;
            private readonly int _tokenLength;
            private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);

            public MemeNameGenerator(ulong seed, string tokensCsv, int tokenLength)
            {
                _rng = new KeyDerivation.SplitMix64(seed);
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
            ulong seed = KeyDerivation.Fnv1a32(state.EffectiveBlueprintId + "|" + options.memeTokensCsv) ^ 0x47554E4D55UL;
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

            // 1. BlendShapes (preserving MMD & Base Viseme/Eyelid)
            if (options.memeObfuscateBlendShapes)
            {
                ObfuscateBlendShapes(context, context.AvatarRootObject, options, protectedBlendShapes, gen, blendShapeMap, state);
            }

            // 2. Non-bone, non-Body GameObjects
            if (options.memeObfuscateNonBoneObjects)
            {
                ObfuscateNonBoneObjects(context.AvatarRootObject, options, gen, pathRemap, state);
            }

            // 3. Rewrite reachable AnimationClips if any BlendShape or Transform path changed
            if (blendShapeMap.Count > 0 || pathRemap.Count > 0)
            {
                RewriteReachableClips(context, context.AvatarRootObject, blendShapeMap, pathRemap, options.memeObfuscateAssetNames ? gen : null);
            }
            else if (options.memeObfuscateAssetNames)
            {
                RewriteReachableClips(context, context.AvatarRootObject, blendShapeMap, pathRemap, gen);
            }

            // 4. Rename cloned Mesh / Material asset names
            if (options.memeObfuscateAssetNames)
            {
                foreach (var mat in state.ClonedMaterials.Values)
                {
                    if (mat != null)
                    {
                        mat.name = gen.NextUnique();
                    }
                }
                foreach (var r in state.ProtectedRenderers)
                {
                    if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                    {
                        smr.sharedMesh.name = gen.NextUnique();
                    }
                    else if (r is MeshRenderer mr)
                    {
                        var mf = mr.GetComponent<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null)
                        {
                            mf.sharedMesh.name = gen.NextUnique();
                        }
                    }
                }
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

            // Protect all Humanoid bones and their ancestors
            var animator = avatarRoot.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
            {
                foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (bone == HumanBodyBones.LastBone) continue;
                    Transform bt = animator.GetBoneTransform(bone);
                    while (bt != null && bt != avatarRoot.transform)
                    {
                        protectedTransforms.Add(bt);
                        bt = bt.parent;
                    }
                }
            }

            // Protect fallback / progress bar subtrees completely (root + all children)
            AddSubtreeTransforms(protectedTransforms, state.ActiveFallbackObject != null ? state.ActiveFallbackObject.transform : null);
            AddSubtreeTransforms(protectedTransforms, options.fallbackReplacementObject != null ? options.fallbackReplacementObject.transform : null);
            AddSubtreeTransforms(protectedTransforms, options.customProgressBarRenderer != null ? options.customProgressBarRenderer.transform : null);
            AddSubtreeTransforms(protectedTransforms, state.AutoCreatedProgressBarObject != null ? state.AutoCreatedProgressBarObject.transform : null);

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

        private static void RewriteReachableClips(
            BuildContext context,
            GameObject avatarRoot,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            Dictionary<string, string> pathRemap,
            MemeNameGenerator assetNameGen)
        {
#if OAS_VRCSDK3_AVATARS
            var descriptor = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null || descriptor.baseAnimationLayers == null)
            {
                return;
            }

            var visitedClips = new HashSet<AnimationClip>();
            var layers = descriptor.baseAnimationLayers;
            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].isDefault || !(layers[i].animatorController is AnimatorController ctrl))
                {
                    continue;
                }
                if (assetNameGen != null && context.IsTemporaryAsset(ctrl))
                {
                    ctrl.name = assetNameGen.NextUnique();
                }
                var controllerClips = new HashSet<AnimationClip>();
                CollectControllerClips(ctrl, controllerClips);
                foreach (var clip in controllerClips)
                {
                    if (clip == null || !visitedClips.Add(clip))
                    {
                        continue;
                    }
                    if (!context.IsTemporaryAsset(clip))
                    {
                        continue;
                    }
                    if (clip.name.StartsWith("proxy_", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    RewriteClip(clip, blendShapeMap, pathRemap);
                    if (assetNameGen != null)
                    {
                        clip.name = assetNameGen.NextUnique();
                    }
                }
            }
#endif
        }

        private static void CollectControllerClips(AnimatorController ctrl, HashSet<AnimationClip> clips)
        {
            if (ctrl == null) return;
            foreach (var c in ctrl.animationClips)
            {
                if (c != null) clips.Add(c);
            }
            var layers = ctrl.layers;
            if (layers == null) return;
            for (int i = 0; i < layers.Length; i++)
            {
                CollectStateMachineClips(layers[i].stateMachine, clips);
            }
        }

        private static void CollectStateMachineClips(AnimatorStateMachine sm, HashSet<AnimationClip> clips)
        {
            if (sm == null) return;
            foreach (var cs in sm.states)
            {
                if (cs.state != null)
                {
                    CollectMotionClips(cs.state.motion, clips);
                }
            }
            foreach (var sub in sm.stateMachines)
            {
                CollectStateMachineClips(sub.stateMachine, clips);
            }
        }

        private static void CollectMotionClips(Motion motion, HashSet<AnimationClip> clips)
        {
            if (motion is AnimationClip clip)
            {
                clips.Add(clip);
            }
            else if (motion is BlendTree bt)
            {
                foreach (var ch in bt.children)
                {
                    CollectMotionClips(ch.motion, clips);
                }
            }
        }

        private static void RewriteClip(
            AnimationClip clip,
            Dictionary<(string relPath, string oldName), string> blendShapeMap,
            Dictionary<string, string> pathRemap)
        {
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
        }
    }
}
