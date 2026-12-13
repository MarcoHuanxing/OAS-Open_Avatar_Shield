using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Scans all reachable Playable Layer AnimationClips on a VRCAvatarDescriptor to collect
    /// every material property animated by float or object-reference curves so static material
    /// parameter obfuscation and _MainTex slot isolation NEVER conflict with avatar animations.
    /// </summary>
    internal static class AnimatedPropertyScanner
    {
        public static HashSet<string> CollectAnimatedMaterialProperties(GameObject avatarRoot)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
#if OAS_VRCSDK3_AVATARS
            if (avatarRoot == null)
            {
                return result;
            }
            var descriptor = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null)
            {
                return result;
            }

            var clips = new HashSet<AnimationClip>();
            CollectLayerClips(descriptor.baseAnimationLayers, clips);
            CollectLayerClips(descriptor.specialAnimationLayers, clips);

            foreach (var clip in clips)
            {
                if (clip == null) continue;
                ScanBindings(AnimationUtility.GetCurveBindings(clip), result);
                ScanBindings(AnimationUtility.GetObjectReferenceCurveBindings(clip), result);
            }
#endif
            return result;
        }

        private static void ScanBindings(EditorCurveBinding[] bindings, HashSet<string> result)
        {
            if (bindings == null) return;
            for (int i = 0; i < bindings.Length; i++)
            {
                string prop = bindings[i].propertyName;
                if (string.IsNullOrEmpty(prop) || !prop.StartsWith("material.", StringComparison.Ordinal))
                {
                    continue;
                }
                string matProp = prop.Substring("material.".Length);
                int dotIdx = matProp.IndexOf('.');
                if (dotIdx > 0)
                {
                    matProp = matProp.Substring(0, dotIdx);
                }
                if (!string.IsNullOrEmpty(matProp))
                {
                    result.Add(matProp);
                }
            }
        }

#if OAS_VRCSDK3_AVATARS
        private static void CollectLayerClips(
            VRCAvatarDescriptor.CustomAnimLayer[] animLayers,
            HashSet<AnimationClip> clips)
        {
            if (animLayers == null) return;
            for (int i = 0; i < animLayers.Length; i++)
            {
                if (animLayers[i].isDefault || !(animLayers[i].animatorController is AnimatorController ctrl))
                {
                    continue;
                }
                var allClips = ctrl.animationClips;
                if (allClips != null)
                {
                    for (int c = 0; c < allClips.Length; c++)
                    {
                        if (allClips[c] != null) clips.Add(allClips[c]);
                    }
                }
                var layers = ctrl.layers;
                if (layers == null) continue;
                var visitedSm = new HashSet<AnimatorStateMachine>();
                for (int l = 0; l < layers.Length; l++)
                {
                    if (layers[l].syncedLayerIndex < 0)
                    {
                        CollectStateMachineClips(layers[l].stateMachine, visitedSm, clips);
                    }
                }
            }
        }

        private static void CollectStateMachineClips(
            AnimatorStateMachine sm,
            HashSet<AnimatorStateMachine> visitedSm,
            HashSet<AnimationClip> clips)
        {
            if (sm == null || !visitedSm.Add(sm)) return;
            var states = sm.states;
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i].state != null)
                {
                    CollectMotionClips(states[i].state.motion, clips);
                }
            }
            var subs = sm.stateMachines;
            for (int i = 0; i < subs.Length; i++)
            {
                CollectStateMachineClips(subs[i].stateMachine, visitedSm, clips);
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
                var children = bt.children;
                for (int i = 0; i < children.Length; i++)
                {
                    CollectMotionClips(children[i].motion, clips);
                }
            }
        }
#endif
    }
}
