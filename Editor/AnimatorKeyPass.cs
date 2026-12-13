using System.Collections.Generic;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Injects Expression Parameters (8 Synced Floats = 64/256 bits, default 0.0 in upload builds)
    /// and a minimal 1-state FX Animator layer (Direct BlendTree with WD ON & normalization disabled
    /// driving 8 Simple1D sub-trees -> material._OasKey0..7). Secret 56-bit key is NEVER stored in .vrca.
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

            ExecuteOscDualSymmetric(context, context.AvatarRootObject, descriptor, state);
#endif
        }

#if OAS_VRCSDK3_AVATARS
        private static void ExecuteOscDualSymmetric(
            BuildContext context,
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

            // ONLY allow Play Mode local preview defaults when running in Unity Editor Play Mode.
            // VRCSDK uploads run OnPreprocessAvatar in Edit Mode (Application.isPlaying == false),
            // so real uploads are ALWAYS locked (0.0).
            bool playModePreview = state.Options.allowPlayModeLocalUnlock && state.IsPlayMode;

            // 1. Expression Parameters: 8 Synced Floats (64 / 256 bits), default 0.0 in upload builds
            VRCExpressionParameters origExprParams = descriptor.expressionParameters;
            VRCExpressionParameters exprParams = origExprParams != null
                ? UnityEngine.Object.Instantiate(origExprParams)
                : ScriptableObject.CreateInstance<VRCExpressionParameters>();
            exprParams.name = (origExprParams != null ? origExprParams.name : "OAS_Params") + "_OAS";
            context.AssetSaver.SaveAsset(exprParams);
            if (origExprParams != null)
            {
                ObjectRegistry.RegisterReplacedObject(origExprParams, exprParams);
            }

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
            descriptor.customExpressions = true;
            descriptor.expressionParameters = exprParams;

            // 2. FX Controller: 1 layer, 1 state (WD ON), 0 transitions, 0 ParameterDrivers,
            //    1 Direct BlendTree (OAS_One = 1.0, normalization disabled) -> 8x Simple1D (0..127)
            if (!TryCloneFxController(context, descriptor, "OAS_OSC_FX", out AnimatorController fxController, out int fxIndex))
            {
                return;
            }

            const string oneParam = "OAS_One";
            EnsureParameter(fxController, oneParam, AnimatorControllerParameterType.Float, 0, 1.0f);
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
            context.AssetSaver.SaveAsset(directTree);

            var childMotions = new ChildMotion[8];
            for (int i = 0; i < 8; i++)
            {
                string propName = MeshScramblePass.KeyPropertyName + i;
                AnimationClip zeroClip = CreateConstantPropertyClip(
                    $"OAS_OscLimb{i}_0", avatarRoot, state.ProtectedRenderers, propName, 0.0f);
                AnimationClip maxClip = CreateConstantPropertyClip(
                    $"OAS_OscLimb{i}_127", avatarRoot, state.ProtectedRenderers, propName, 127.0f);
                context.AssetSaver.SaveAsset(zeroClip);
                context.AssetSaver.SaveAsset(maxClip);

                var limbTree = new BlendTree
                {
                    name = $"OAS_OscLimbTree{i}",
                    blendType = BlendTreeType.Simple1D,
                    blendParameter = paramNames[i],
                    useAutomaticThresholds = false
                };
                context.AssetSaver.SaveAsset(limbTree);
                limbTree.children = new[]
                {
                    new ChildMotion { motion = zeroClip, threshold = 0.0f, timeScale = 1.0f },
                    new ChildMotion { motion = maxClip, threshold = 1.0f, timeScale = 1.0f }
                };

                childMotions[i] = new ChildMotion
                {
                    motion = limbTree,
                    timeScale = 1.0f,
                    directBlendParameter = oneParam
                };
            }
            directTree.children = childMotions;
            SetDirectBlendTreeNormalized(directTree, false);

            var sm = new AnimatorStateMachine { name = "OAS_OscKeyLayer" };
            context.AssetSaver.SaveAsset(sm);
            var passState = sm.AddState("OscKeyPassThrough");
            context.AssetSaver.SaveAsset(passState);
            passState.motion = directTree;
            passState.writeDefaultValues = true;
            sm.defaultState = passState;

            fxController.AddLayer(new AnimatorControllerLayer
            {
                name = "OAS_OscKeyDriver",
                defaultWeight = 1.0f,
                stateMachine = sm
            });

            if (useFallbackPresentation)
            {
                InjectFallbackPresentationLayer(context, avatarRoot, fxController, state, progParamName, playModePreview);
            }

            AssignFxController(descriptor, fxController, fxIndex);
        }

        private static void InjectFallbackPresentationLayer(
            BuildContext context,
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
                    var barGo = new GameObject("OAS_UnlockProgressBar");
                    barGo.transform.SetParent(avatarRoot.transform, false);
                    barGo.transform.localPosition = state.Options.progressBarLocalOffset;
                    barGo.transform.localScale = new Vector3(
                        Mathf.Max(0.05f, state.Options.progressBarSize.x),
                        Mathf.Max(0.01f, state.Options.progressBarSize.y),
                        1.0f);
                    var mf = barGo.AddComponent<MeshFilter>();
                    mf.sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
                    var mr = barGo.AddComponent<MeshRenderer>();
                    var barMat = new Material(barShader) { name = "OAS_ProgressBar_Mat" };
                    barMat.SetFloat("_OasProgress", 0f);
                    context.AssetSaver.SaveAsset(barMat);
                    mr.sharedMaterial = barMat;
                    progRenderer = mr;
                    state.AutoCreatedProgressBarObject = barGo;
                }
            }

            GameObject fallbackGo = state.ActiveFallbackObject ?? state.Options.fallbackReplacementObject;
            if (fallbackGo != null && fallbackGo.transform.IsChildOf(avatarRoot.transform))
            {
                fallbackGo.SetActive(!playModePreview);
            }

            var locked0Clip = new AnimationClip { name = "OAS_Fallback_Prog0" };
            var locked1Clip = new AnimationClip { name = "OAS_Fallback_Prog1" };
            var unlockedClip = new AnimationClip { name = "OAS_Fallback_Unlocked" };
            context.AssetSaver.SaveAsset(locked0Clip);
            context.AssetSaver.SaveAsset(locked1Clip);
            context.AssetSaver.SaveAsset(unlockedClip);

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

            if (fallbackGo != null && fallbackGo.transform.IsChildOf(avatarRoot.transform))
            {
                string rel = AnimationUtility.CalculateTransformPath(fallbackGo.transform, avatarRoot.transform);
                var b = EditorCurveBinding.FloatCurve(rel, typeof(GameObject), "m_IsActive");
                AnimationUtility.SetEditorCurve(locked0Clip, b, curveOn);
                AnimationUtility.SetEditorCurve(locked1Clip, b, curveOn);
                AnimationUtility.SetEditorCurve(unlockedClip, b, curveOff);
            }

            if (progRenderer != null && progRenderer.transform.IsChildOf(avatarRoot.transform))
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
            context.AssetSaver.SaveAsset(progTree);
            progTree.children = new[]
            {
                new ChildMotion { motion = locked0Clip, threshold = 0.0f, timeScale = 1.0f },
                new ChildMotion { motion = locked1Clip, threshold = 1.0f, timeScale = 1.0f }
            };

            var sm = new AnimatorStateMachine { name = "OAS_FallbackPresentation" };
            context.AssetSaver.SaveAsset(sm);
            var lockedState = sm.AddState("LockedOrLoading");
            context.AssetSaver.SaveAsset(lockedState);
            lockedState.motion = progTree;
            lockedState.writeDefaultValues = false;

            var unlockedState = sm.AddState("Unlocked");
            context.AssetSaver.SaveAsset(unlockedState);
            unlockedState.motion = unlockedClip;
            unlockedState.writeDefaultValues = false;
            sm.defaultState = lockedState;

            var toUnlocked = lockedState.AddTransition(unlockedState);
            context.AssetSaver.SaveAsset(toUnlocked);
            toUnlocked.hasExitTime = false;
            toUnlocked.duration = 0f;
            toUnlocked.canTransitionToSelf = false;
            toUnlocked.AddCondition(AnimatorConditionMode.Greater, 0.98f, progParamName);

            var toLocked = unlockedState.AddTransition(lockedState);
            context.AssetSaver.SaveAsset(toLocked);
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

        private static bool TryCloneFxController(
            BuildContext context,
            VRCAvatarDescriptor descriptor,
            string fallbackName,
            out AnimatorController fxController,
            out int fxIndex)
        {
            descriptor.customizeAnimationLayers = true;
            var layers = descriptor.baseAnimationLayers;
            fxIndex = -1;
            if (layers != null)
            {
                for (int i = 0; i < layers.Length; i++)
                {
                    if (layers[i].type == VRCAvatarDescriptor.AnimLayerType.FX)
                    {
                        fxIndex = i;
                        break;
                    }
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
                if (context.IsTemporaryAsset(existing))
                {
                    fxController = existing;
                }
                else
                {
                    fxController = UnityEngine.Object.Instantiate(existing);
                    fxController.name = existing.name + "_OAS";
                    context.AssetSaver.SaveAsset(fxController);
                    ObjectRegistry.RegisterReplacedObject(existing, fxController);
                }
            }
            else
            {
                fxController = new AnimatorController { name = fallbackName };
                context.AssetSaver.SaveAsset(fxController);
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

        private static void SetDirectBlendTreeNormalized(BlendTree tree, bool normalized)
        {
            if (tree == null)
            {
                return;
            }
            var so = new SerializedObject(tree);
            SerializedProperty prop = so.FindProperty("m_NormalizedBlendValues");
            if (prop != null)
            {
                prop.boolValue = normalized;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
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
