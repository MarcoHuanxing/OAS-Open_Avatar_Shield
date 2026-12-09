using System;
using System.Collections.Generic;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Injects 1 synced 8-bit Int parameter (8 / 256 bits) into VRCExpressionParameters and
    /// 1 compact FX AnimatorController layer:
    ///   - Locked (default): sets material._OasKey = 0; attaches localOnly VRCAvatarParameterDriver self-heal.
    ///   - Unlocked: Direct BlendTree summing 8 constant bit clips (1, 2, 4, 8, 16, 32, 64, 128)
    ///     weighted by 8 local Float bit flags (0 or 1) to exact targetKey [1..255].
    /// Transitions evaluate standard Int Equals/NotEqual on the synced 8-bit Int so both local
    /// and remote clients unlock identically without running ParameterDrivers on remote clients.
    /// </summary>
    internal sealed class AnimatorKeyPass : Pass<AnimatorKeyPass>
    {
        public override string DisplayName => "OpenAvatarShield: Inject 8-Bit Synced FX Key Driver";

        protected override void Execute(BuildContext context)
        {
#if OAS_VRCSDK3_AVATARS
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null || state.Secrets == null)
            {
                return;
            }

            if (!state.Options.injectFxLayer || state.ProtectedRenderers.Count == 0)
            {
                return;
            }

            var descriptor = context.AvatarRootObject.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null)
            {
                Debug.LogWarning("[OpenAvatarShield] VRCAvatarDescriptor not found on avatar root; skipping FX key injection.");
                return;
            }

            string hash = state.Secrets.ShortHashHex;
            int targetKey = state.Secrets.TargetKey;

            string keyParamName = state.Options.randomizeParameterNames
                ? ("OAS_K_" + hash)
                : (string.IsNullOrWhiteSpace(state.Options.keyParameterName) ? "OAS_Key" : state.Options.keyParameterName.Trim());

            var bitParamNames = new string[8];
            for (int b = 0; b < 8; b++)
            {
                bitParamNames[b] = state.Options.randomizeParameterNames
                    ? ("OAS_B" + b + "_" + hash)
                    : ("_OasBit" + b);
            }

            state.ResolvedKeyParamName = keyParamName;
            state.ResolvedBitParamNames = bitParamNames;

            InjectExpressionParameter(descriptor, keyParamName, targetKey);
            InjectFxLayer(context.AvatarRootObject, descriptor, state.ProtectedRenderers, keyParamName, bitParamNames, targetKey, hash);
#endif
        }

#if OAS_VRCSDK3_AVATARS
        private static void InjectExpressionParameter(
            VRCAvatarDescriptor descriptor,
            string keyParamName,
            int targetKey)
        {
            VRCExpressionParameters exprParams = descriptor.expressionParameters != null
                ? UnityEngine.Object.Instantiate(descriptor.expressionParameters)
                : ScriptableObject.CreateInstance<VRCExpressionParameters>();

            exprParams.name = (descriptor.expressionParameters != null ? descriptor.expressionParameters.name : "OAS_Params") + "_OAS";

            var list = new List<VRCExpressionParameters.Parameter>();
            if (exprParams.parameters != null)
            {
                for (int i = 0; i < exprParams.parameters.Length; i++)
                {
                    var p = exprParams.parameters[i];
                    if (p != null && p.name != keyParamName)
                    {
                        list.Add(p);
                    }
                }
            }

            list.Add(new VRCExpressionParameters.Parameter
            {
                name = keyParamName,
                valueType = VRCExpressionParameters.ValueType.Int,
                defaultValue = targetKey,
                saved = false,
                networkSynced = true
            });

            exprParams.parameters = list.ToArray();

            int totalCost = exprParams.CalcTotalCost();
            if (totalCost > VRCExpressionParameters.MAX_PARAMETER_COST)
            {
                Debug.LogError(
                    $"[OpenAvatarShield] Expression parameter sync budget exceeded ({totalCost}/{VRCExpressionParameters.MAX_PARAMETER_COST} bits) " +
                    $"after adding 8-bit Int '{keyParamName}'. Free at least 8 synced bits in VRCExpressionParameters.");
            }

            descriptor.expressionParameters = exprParams;
        }

        private static void InjectFxLayer(
            GameObject avatarRoot,
            VRCAvatarDescriptor descriptor,
            HashSet<Renderer> protectedRenderers,
            string keyParamName,
            string[] bitParamNames,
            int targetKey,
            string hash)
        {
            descriptor.customizeAnimationLayers = true;
            var layers = descriptor.baseAnimationLayers;
            int fxIndex = -1;
            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].type == VRCAvatarDescriptor.AnimLayerType.FX)
                {
                    fxIndex = i;
                    break;
                }
            }

            if (fxIndex < 0)
            {
                Debug.LogWarning("[OpenAvatarShield] FX playable layer slot not found on VRCAvatarDescriptor.");
                return;
            }

            AnimatorController fxController;
            if (!layers[fxIndex].isDefault && layers[fxIndex].animatorController is AnimatorController existing)
            {
                fxController = UnityEngine.Object.Instantiate(existing);
                fxController.name = existing.name + "_OAS";
            }
            else
            {
                fxController = new AnimatorController { name = "OAS_FX_" + hash };
            }

            EnsureParameter(fxController, keyParamName, AnimatorControllerParameterType.Int, 0, 0f);
            for (int b = 0; b < 8; b++)
            {
                float bitDefault = ((targetKey >> b) & 1) == 1 ? 1.0f : 0.0f;
                EnsureParameter(fxController, bitParamNames[b], AnimatorControllerParameterType.Float, 0, bitDefault);
            }

            // Build 1 locked clip (_OasKey = 0) and 8 bit-weight clips (_OasKey = 1, 2, 4, 8, 16, 32, 64, 128)
            AnimationClip lockedClip = CreateConstantKeyClip(
                "OAS_Locked_" + hash, avatarRoot, protectedRenderers, 0.0f);

            var directTree = new BlendTree
            {
                name = "OAS_Key8BitSum_" + hash,
                blendType = BlendTreeType.Direct,
                useAutomaticThresholds = false
            };

            var childMotions = new ChildMotion[8];
            for (int b = 0; b < 8; b++)
            {
                float bitWeightValue = (float)(1 << b);
                AnimationClip bitClip = CreateConstantKeyClip(
                    $"OAS_Bit{b}_{hash}", avatarRoot, protectedRenderers, bitWeightValue);

                childMotions[b] = new ChildMotion
                {
                    motion = bitClip,
                    timeScale = 1.0f,
                    directBlendParameter = bitParamNames[b]
                };
            }
            directTree.children = childMotions;

            var sm = new AnimatorStateMachine { name = "OAS_KeyLayer_" + hash };

            var lockedState = sm.AddState("Locked");
            lockedState.motion = lockedClip;
            lockedState.writeDefaultValues = false;

            // Local-only self-heal driver in case another layer resets the synced Int locally.
            var driver = lockedState.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.localOnly = true;
            driver.parameters.Add(new VRC_AvatarParameterDriver.Parameter
            {
                type = VRC_AvatarParameterDriver.ChangeType.Set,
                name = keyParamName,
                value = targetKey
            });

            var unlockedState = sm.AddState("Unlocked");
            unlockedState.motion = directTree;
            unlockedState.writeDefaultValues = false;

            sm.defaultState = lockedState;

            var toUnlocked = lockedState.AddTransition(unlockedState);
            toUnlocked.hasExitTime = false;
            toUnlocked.duration = 0f;
            toUnlocked.canTransitionToSelf = false;
            toUnlocked.AddCondition(AnimatorConditionMode.Equals, targetKey, keyParamName);

            var toLocked = unlockedState.AddTransition(lockedState);
            toLocked.hasExitTime = false;
            toLocked.duration = 0f;
            toLocked.canTransitionToSelf = false;
            toLocked.AddCondition(AnimatorConditionMode.NotEqual, targetKey, keyParamName);

            var newLayer = new AnimatorControllerLayer
            {
                name = "OAS_KeyDriver_" + hash,
                defaultWeight = 1.0f,
                stateMachine = sm
            };
            fxController.AddLayer(newLayer);

            layers[fxIndex].isDefault = false;
            layers[fxIndex].animatorController = fxController;
            descriptor.baseAnimationLayers = layers;
        }

        private static void EnsureParameter(
            AnimatorController controller,
            string paramName,
            AnimatorControllerParameterType paramType,
            int defaultInt,
            float defaultFloat)
        {
            var existing = controller.parameters;
            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i].name == paramName)
                {
                    existing[i].type = paramType;
                    existing[i].defaultInt = defaultInt;
                    existing[i].defaultFloat = defaultFloat;
                    controller.parameters = existing;
                    return;
                }
            }

            controller.AddParameter(new AnimatorControllerParameter
            {
                name = paramName,
                type = paramType,
                defaultInt = defaultInt,
                defaultFloat = defaultFloat
            });
        }

        private static AnimationClip CreateConstantKeyClip(
            string clipName,
            GameObject avatarRoot,
            HashSet<Renderer> renderers,
            float keyValue)
        {
            var clip = new AnimationClip { name = clipName };
            var curve = new AnimationCurve(
                new Keyframe(0f, keyValue),
                new Keyframe(1f / 60f, keyValue));

            string propPath = "material." + MeshScramblePass.KeyPropertyName;
            foreach (var r in renderers)
            {
                if (r == null)
                {
                    continue;
                }
                string relPath = AnimationUtility.CalculateTransformPath(r.transform, avatarRoot.transform);
                var binding = EditorCurveBinding.FloatCurve(relPath, r.GetType(), propPath);
                AnimationUtility.SetEditorCurve(clip, binding, curve);
            }

            return clip;
        }
#endif
    }
}
