using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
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
    /// Injects Expression Parameters and a minimal FX Animator layer:
    /// - OscDualSymmetric (v0.2): 8 Synced Floats (64/256 bits, default 0.0, saved=false) +
    ///   1 FX layer with 1 state (OscKeyPassThrough), 0 transitions, 0 ParameterDrivers,
    ///   1 Direct BlendTree of 8 constant clips (material._OasKey0..7 = 127.0f).
    ///   Secret 56-bit key is NEVER stored in .vrca!
    /// - OfflineLut (v0.1): 1 Synced 8-bit Int (8/256 bits) + 1 FX layer (Locked/Unlocked).
    /// </summary>
    internal sealed class AnimatorKeyPass : Pass<AnimatorKeyPass>
    {
        public override string DisplayName => "OpenAvatarShield: Inject FX Key Driver";

        protected override void Execute(BuildContext context)
        {
#if OAS_VRCSDK3_AVATARS
            var state = context.GetState<ShieldBuildContext>();
            if (!state.Enabled || state.Options == null)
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

            if (state.Mode == ShieldMode.OscDualSymmetric)
            {
                ExecuteOscDualSymmetric(context.AvatarRootObject, descriptor, state);
            }
            else
            {
                ExecuteOfflineLut(context.AvatarRootObject, descriptor, state);
            }
#endif
        }

#if OAS_VRCSDK3_AVATARS
        private static void ExecuteOscDualSymmetric(
            GameObject avatarRoot,
            VRCAvatarDescriptor descriptor,
            ShieldBuildContext state)
        {
            string prefix = state.ResolvedOscParamPrefix ?? "OAS_K_";
            var paramNames = new string[8];
            for (int i = 0; i < 8; i++)
            {
                paramNames[i] = prefix + i;
            }

            // ONLY allow Play Mode local preview defaults when NOT building a VRChat upload player!
            bool playModePreview = state.Options.allowPlayModeLocalUnlock && !BuildPipeline.isBuildingPlayer;

            // 1. Expression Parameters: 8 Synced Floats (64 / 256 bits), default 0.0 in upload builds
            VRCExpressionParameters exprParams = descriptor.expressionParameters != null
                ? UnityEngine.Object.Instantiate(descriptor.expressionParameters)
                : ScriptableObject.CreateInstance<VRCExpressionParameters>();
            exprParams.name = (descriptor.expressionParameters != null ? descriptor.expressionParameters.name : "OAS_Params") + "_OAS";

            var nameSet = new HashSet<string>(paramNames);
            bool useFallbackPresentation = state.Options.lockedMode == LockedPresentationMode.FallbackAndProgressBar;
            string progParamName = prefix + "Prog";
            if (useFallbackPresentation)
            {
                nameSet.Add(progParamName);
            }

            var list = new List<VRCExpressionParameters.Parameter>();
            if (exprParams.parameters != null)
            {
                for (int i = 0; i < exprParams.parameters.Length; i++)
                {
                    var p = exprParams.parameters[i];
                    if (p != null && !nameSet.Contains(p.name))
                    {
                        list.Add(p);
                    }
                }
            }

            for (int i = 0; i < 8; i++)
            {
                float defVal = playModePreview ? (state.OscKeyLimbs[i] / 127.0f) : 0.0f;
                list.Add(new VRCExpressionParameters.Parameter
                {
                    name = paramNames[i],
                    valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = defVal,
                    saved = false,
                    networkSynced = true
                });
            }

            if (useFallbackPresentation)
            {
                list.Add(new VRCExpressionParameters.Parameter
                {
                    name = progParamName,
                    valueType = VRCExpressionParameters.ValueType.Float,
                    defaultValue = playModePreview ? 1.0f : 0.0f,
                    saved = false,
                    networkSynced = true
                });
            }

            exprParams.parameters = list.ToArray();
            int totalCost = exprParams.CalcTotalCost();
            if (totalCost > VRCExpressionParameters.MAX_PARAMETER_COST)
            {
                Debug.LogError(
                    $"[OpenAvatarShield] Expression parameter sync budget exceeded ({totalCost}/{VRCExpressionParameters.MAX_PARAMETER_COST} bits) " +
                    "after adding 8 Synced Floats (64 bits) for OSC Dual-Symmetric mode.");
            }
            descriptor.expressionParameters = exprParams;

            // 2. FX Controller: 1 layer, 1 state, 0 transitions, 0 ParameterDrivers, 1 Direct BlendTree (8 clips)
            if (!TryCloneFxController(descriptor, "OAS_OSC_FX", out AnimatorController fxController, out int fxIndex))
            {
                return;
            }

            for (int i = 0; i < 8; i++)
            {
                float defVal = playModePreview ? (state.OscKeyLimbs[i] / 127.0f) : 0.0f;
                EnsureParameter(fxController, paramNames[i], AnimatorControllerParameterType.Float, 0, defVal);
            }

            var directTree = new BlendTree
            {
                name = "OAS_OscPassThrough",
                blendType = BlendTreeType.Direct,
                useAutomaticThresholds = false
            };

            var childMotions = new ChildMotion[8];
            for (int i = 0; i < 8; i++)
            {
                string propName = MeshScramblePass.KeyPropertyName + i;
                AnimationClip limbClip = CreateConstantPropertyClip(
                    $"OAS_OscLimb{i}", avatarRoot, state.ProtectedRenderers, propName, 127.0f);

                childMotions[i] = new ChildMotion
                {
                    motion = limbClip,
                    timeScale = 1.0f,
                    directBlendParameter = paramNames[i]
                };
            }
            directTree.children = childMotions;

            var sm = new AnimatorStateMachine { name = "OAS_OscKeyLayer" };
            var passState = sm.AddState("OscKeyPassThrough");
            passState.motion = directTree;
            passState.writeDefaultValues = false;
            sm.defaultState = passState;

            fxController.AddLayer(new AnimatorControllerLayer
            {
                name = "OAS_OscKeyDriver",
                defaultWeight = 1.0f,
                stateMachine = sm
            });

            if (useFallbackPresentation)
            {
                InjectFallbackPresentationLayer(avatarRoot, fxController, state, progParamName, playModePreview);
            }

            AssignFxController(descriptor, fxController, fxIndex);
        }

        private static void InjectFallbackPresentationLayer(
            GameObject avatarRoot,
            AnimatorController fxController,
            ShieldBuildContext state,
            string progParamName,
            bool playModePreview)
        {
            EnsureParameter(fxController, progParamName, AnimatorControllerParameterType.Float, 0, playModePreview ? 1.0f : 0.0f);

            Renderer progRenderer = state.Options.customProgressBarRenderer;
            if (progRenderer == null && state.Options.autoCreateProgressBar)
            {
                Shader barShader = Shader.Find("OpenAvatarShield/ProgressBar");
                if (barShader != null)
                {
                    GameObject barGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    barGo.name = "OAS_UnlockProgressBar";
                    var col = barGo.GetComponent<Collider>();
                    if (col != null)
                    {
                        UnityEngine.Object.DestroyImmediate(col);
                    }
                    barGo.transform.SetParent(avatarRoot.transform, false);
                    barGo.transform.localPosition = state.Options.progressBarLocalOffset;
                    barGo.transform.localScale = new Vector3(
                        Mathf.Max(0.05f, state.Options.progressBarSize.x),
                        Mathf.Max(0.01f, state.Options.progressBarSize.y),
                        1.0f);
                    var mr = barGo.GetComponent<MeshRenderer>();
                    var barMat = new Material(barShader) { name = "OAS_ProgressBar_Mat" };
                    barMat.SetFloat("_OasProgress", 0f);
                    mr.sharedMaterial = barMat;
                    progRenderer = mr;
                    state.AutoCreatedProgressBarObject = barGo;
                }
            }

            GameObject fallbackGo = state.Options.fallbackReplacementObject;

            var locked0Clip = new AnimationClip { name = "OAS_Fallback_Prog0" };
            var locked1Clip = new AnimationClip { name = "OAS_Fallback_Prog1" };
            var unlockedClip = new AnimationClip { name = "OAS_Fallback_Unlocked" };

            var curveOn = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f / 60f, 1f));
            var curveOff = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1f / 60f, 0f));

            // Toggle real protected renderers OFF while locked, ON when unlocked
            foreach (var r in state.ProtectedRenderers)
            {
                if (r == null) continue;
                string rel = AnimationUtility.CalculateTransformPath(r.transform, avatarRoot.transform);
                var b = EditorCurveBinding.FloatCurve(rel, typeof(GameObject), "m_IsActive");
                AnimationUtility.SetEditorCurve(locked0Clip, b, curveOff);
                AnimationUtility.SetEditorCurve(locked1Clip, b, curveOff);
                AnimationUtility.SetEditorCurve(unlockedClip, b, curveOn);
            }

            if (fallbackGo != null)
            {
                string rel = AnimationUtility.CalculateTransformPath(fallbackGo.transform, avatarRoot.transform);
                var b = EditorCurveBinding.FloatCurve(rel, typeof(GameObject), "m_IsActive");
                AnimationUtility.SetEditorCurve(locked0Clip, b, curveOn);
                AnimationUtility.SetEditorCurve(locked1Clip, b, curveOn);
                AnimationUtility.SetEditorCurve(unlockedClip, b, curveOff);
            }

            if (progRenderer != null)
            {
                string rel = AnimationUtility.CalculateTransformPath(progRenderer.transform, avatarRoot.transform);
                var activeB = EditorCurveBinding.FloatCurve(rel, typeof(GameObject), "m_IsActive");
                AnimationUtility.SetEditorCurve(locked0Clip, activeB, curveOn);
                AnimationUtility.SetEditorCurve(locked1Clip, activeB, curveOn);
                AnimationUtility.SetEditorCurve(unlockedClip, activeB, curveOff);

                var progB = EditorCurveBinding.FloatCurve(rel, progRenderer.GetType(), "material._OasProgress");
                AnimationUtility.SetEditorCurve(locked0Clip, progB, curveOff);
                AnimationUtility.SetEditorCurve(locked1Clip, progB, curveOn);
                AnimationUtility.SetEditorCurve(unlockedClip, progB, curveOn);
            }

            var progTree = new BlendTree
            {
                name = "OAS_Progress1D",
                blendType = BlendTreeType.Simple1D,
                blendParameter = progParamName,
                useAutomaticThresholds = false
            };
            progTree.AddChild(locked0Clip, 0.0f);
            progTree.AddChild(locked1Clip, 1.0f);

            var sm = new AnimatorStateMachine { name = "OAS_FallbackPresentation" };
            var lockedState = sm.AddState("LockedOrLoading");
            lockedState.motion = progTree;
            lockedState.writeDefaultValues = false;

            var unlockedState = sm.AddState("Unlocked");
            unlockedState.motion = unlockedClip;
            unlockedState.writeDefaultValues = false;
            sm.defaultState = lockedState;

            var toUnlocked = lockedState.AddTransition(unlockedState);
            toUnlocked.hasExitTime = false;
            toUnlocked.duration = 0f;
            toUnlocked.canTransitionToSelf = false;
            toUnlocked.AddCondition(AnimatorConditionMode.Greater, 0.98f, progParamName);

            var toLocked = unlockedState.AddTransition(lockedState);
            toLocked.hasExitTime = false;
            toLocked.duration = 0f;
            toLocked.canTransitionToSelf = false;
            toLocked.AddCondition(AnimatorConditionMode.Less, 0.50f, progParamName);

            fxController.AddLayer(new AnimatorControllerLayer
            {
                name = "OAS_FallbackPresentation",
                defaultWeight = 1.0f,
                stateMachine = sm
            });
        }

        private static void ExecuteOfflineLut(
            GameObject avatarRoot,
            VRCAvatarDescriptor descriptor,
            ShieldBuildContext state)
        {
            if (state.Secrets == null)
            {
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

            // 1. Expression Parameter: 1 Synced 8-bit Int (8 / 256 bits)
            VRCExpressionParameters exprParams = descriptor.expressionParameters != null
                ? UnityEngine.Object.Instantiate(descriptor.expressionParameters)
                : ScriptableObject.CreateInstance<VRCExpressionParameters>();
            exprParams.name = (descriptor.expressionParameters != null ? descriptor.expressionParameters.name : "OAS_Params") + "_OAS";

            bool useFallbackPresentation = state.Options.lockedMode == LockedPresentationMode.FallbackAndProgressBar;
            string progParamName = prefix + "Prog";
            if (useFallbackPresentation)
            {
                nameSet.Add(progParamName);
            }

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
                    $"after adding 8-bit Int '{keyParamName}'.");
            }
            descriptor.expressionParameters = exprParams;

            // 2. FX Controller: 1 layer, 2 states (Locked/Unlocked + 8-bit Direct BlendTree)
            if (!TryCloneFxController(descriptor, "OAS_FX_" + hash, out AnimatorController fxController, out int fxIndex))
            {
                return;
            }

            EnsureParameter(fxController, keyParamName, AnimatorControllerParameterType.Int, 0, 0f);
            for (int b = 0; b < 8; b++)
            {
                float bitDefault = ((targetKey >> b) & 1) == 1 ? 1.0f : 0.0f;
                EnsureParameter(fxController, bitParamNames[b], AnimatorControllerParameterType.Float, 0, bitDefault);
            }

            AnimationClip lockedClip = CreateConstantPropertyClip(
                "OAS_Locked_" + hash, avatarRoot, state.ProtectedRenderers, MeshScramblePass.KeyPropertyName, 0.0f);

            var directTree = new BlendTree
            {
                name = "OAS_Key8BitSum_" + hash,
                blendType = BlendTreeType.Direct,
                useAutomaticThresholds = false
            };

            var childMotions = new ChildMotion[8];
            for (int b = 0; b < 8; b++)
            {
                AnimationClip bitClip = CreateConstantPropertyClip(
                    $"OAS_Bit{b}_{hash}", avatarRoot, state.ProtectedRenderers, MeshScramblePass.KeyPropertyName, (float)(1 << b));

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

            fxController.AddLayer(new AnimatorControllerLayer
            {
                name = "OAS_KeyDriver_" + hash,
                defaultWeight = 1.0f,
                stateMachine = sm
            });

            AssignFxController(descriptor, fxController, fxIndex);
        }

        private static bool TryCloneFxController(
            VRCAvatarDescriptor descriptor,
            string fallbackName,
            out AnimatorController fxController,
            out int fxIndex)
        {
            descriptor.customizeAnimationLayers = true;
            var layers = descriptor.baseAnimationLayers;
            fxIndex = -1;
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
                fxController = null;
                return false;
            }

            if (!layers[fxIndex].isDefault && layers[fxIndex].animatorController is AnimatorController existing)
            {
                fxController = UnityEngine.Object.Instantiate(existing);
                fxController.name = existing.name + "_OAS";
            }
            else
            {
                fxController = new AnimatorController { name = fallbackName };
            }
            return true;
        }

        private static void AssignFxController(
            VRCAvatarDescriptor descriptor,
            AnimatorController fxController,
            int fxIndex)
        {
            var layers = descriptor.baseAnimationLayers;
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

        private static AnimationClip CreateConstantPropertyClip(
            string clipName,
            GameObject avatarRoot,
            HashSet<Renderer> renderers,
            string shaderPropertyName,
            float value)
        {
            var clip = new AnimationClip { name = clipName };
            var curve = new AnimationCurve(
                new Keyframe(0f, value),
                new Keyframe(1f / 60f, value));

            string propPath = "material." + shaderPropertyName;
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
