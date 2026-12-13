using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Canonical MMD BlendShape vocabulary, VRChat Base Viseme/Eyelid detector, built-in
    /// VRChat Animator parameter whitelist, and PhysBone/Contact/Expression parameter collector
    /// so meme name obfuscation NEVER breaks MMD Dance Worlds, LipSync, Eye Look, or Dynamics.
    /// </summary>
    internal static class MmdAndBaseWhitelist
    {
        public static readonly HashSet<string> MmdBlendShapes = new HashSet<string>(StringComparer.Ordinal)
        {
            // Mouth
            "a", "Ah", "あ",
            "i", "Ch", "い",
            "u", "U", "う",
            "e", "E", "え",
            "o", "Oh", "お",
            "Niyari", "Grin", "にやり",
            "Mouse_2", "∧",
            "Wa", "ワ",
            "Omega", "ω",
            "Mouse_1", "▲",
            "MouseUP", "Mouth Horn Raise", "口角上げ",
            "MouseDW", "Mouth Horn Lower", "口角下げ",
            "MouseWD", "Mouth Side Widen", "口横広げ",
            "n", "ん",
            "Niyari2", "にやり２",
            "a 2", "あ２",
            "□",
            "ω□",
            "Smile", "にっこり",
            "Pero", "ぺろっ",
            "Bero-tehe", "てへぺろ",
            "Bero-tehe2", "てへぺろ２",

            // Eyes
            "Blink", "まばたき",
            "Blink Happy", "笑い",
            "> <", "Close><", "はぅ",
            "EyeSmall", "Pupil", "瞳小",
            "Wink-c", "Wink 2 Right", "ｳｨﾝｸ２右",
            "Wink-b", "Wink 2", "ウィンク２",
            "Wink", "ウィンク",
            "Wink-a", "Wink Right", "ウィンク右",
            "Howawa", "Calm", "なごみ",
            "Jito-eye", "Stare", "じと目",
            "Ha!!!", "Surprised", "びっくり",
            "Kiri-eye", "Slant", "ｷﾘｯ",
            "EyeHeart", "Heart", "はぁと",
            "EyeStar", "Star Eye", "星目",
            "EyeFunky", "恐ろしい子！",
            "O O", "はちゅ目",
            "EyeSmall-v", "瞳縦潰れ",
            "EyeUnderli", "光下",
            "EyHi-Off", "ハイライト消",
            "EyeRef-off", "映り込み消",

            // Eyebrow
            "Smily", "Cheerful", "にこり",
            "Up", "Upper", "上",
            "Down", "Lower", "下",
            "Serious", "真面目",
            "Trouble", "Sadness", "困る",
            "Get angry", "Anger", "怒り",
            "Front", "前",

            // Combined expressions & misc
            "Joy", "喜び",
            "Wao!?", "わぉ!?",
            "Howawa ω", "なごみω",
            "Wail", "悲しむ",
            "Hostility", "敵意",
            "Blush", "照れ",
            "ToothAnon", "歯無し下",
            "ToothBnon", "歯無し上",
            "涙",
            "しいたけ",
            "なぬ！", "はんっ！", "えー", "睨み", "睨む",
            "白目", "瞳大", "頬染め", "青ざめ"
        };

        public static readonly HashSet<string> BuiltInVrcParameters = new HashSet<string>(StringComparer.Ordinal)
        {
            "IsLocal",
            "PreviewMode",
            "Viseme",
            "Voice",
            "GestureLeft",
            "GestureRight",
            "GestureLeftWeight",
            "GestureRightWeight",
            "AngularY",
            "VelocityX",
            "VelocityY",
            "VelocityZ",
            "VelocityMagnitude",
            "Upright",
            "Grounded",
            "Seated",
            "AFK",
            "TrackingType",
            "VRMode",
            "MuteSelf",
            "InStation",
            "Earmuffs",
            "IsOnFriendsList",
            "AvatarVersion",
            "IsAnimatorEnabled",
            "ScaleModified",
            "ScaleFactor",
            "ScaleFactorInverse",
            "EyeHeightAsMeters",
            "EyeHeightAsPercent",
            "VRCEmote",
            "VRCFaceBlendH",
            "VRCFaceBlendV"
        };

        public static bool IsMmdBlendShape(string name)
        {
            return !string.IsNullOrEmpty(name) && MmdBlendShapes.Contains(name);
        }

        public static bool IsBuiltInVrcParameter(string name)
        {
            return !string.IsNullOrEmpty(name) && BuiltInVrcParameters.Contains(name);
        }

        public static bool IsBaseVisemeOrEyelidName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            if (string.Equals(name, "Basis", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return name.StartsWith("vrc.v_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("vrc.blink", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("vrc.lowerlid", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("vrc.looking", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("vrc.eye", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Collects all Animator parameter names referenced by VRCPhysBone and VRCContactReceiver
        /// components via reflection (zero extra asmdef dependencies).
        /// </summary>
        public static HashSet<string> CollectDynamicsProtectedParameters(GameObject avatarRoot)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (avatarRoot == null)
            {
                return set;
            }

            var comps = avatarRoot.GetComponentsInChildren<Component>(includeInactive: true);
            for (int i = 0; i < comps.Length; i++)
            {
                Component comp = comps[i];
                if (comp == null)
                {
                    continue;
                }

                Type t = comp.GetType();
                string typeName = t.Name;
                bool isPhysBone = string.Equals(typeName, "VRCPhysBone", StringComparison.Ordinal) ||
                                  (t.FullName != null && t.FullName.EndsWith(".VRCPhysBone", StringComparison.Ordinal));
                bool isContact = string.Equals(typeName, "VRCContactReceiver", StringComparison.Ordinal) ||
                                 (t.FullName != null && t.FullName.EndsWith(".VRCContactReceiver", StringComparison.Ordinal));
                if (!isPhysBone && !isContact)
                {
                    continue;
                }

                string param = ReadStringMember(comp, "parameter");
                if (string.IsNullOrWhiteSpace(param))
                {
                    continue;
                }

                string trimmed = param.Trim();
                set.Add(trimmed);
                if (isPhysBone)
                {
                    set.Add(trimmed + "_IsGrabbed");
                    set.Add(trimmed + "_IsPosed");
                    set.Add(trimmed + "_Angle");
                    set.Add(trimmed + "_Stretch");
                    set.Add(trimmed + "_Squish");
                }
            }

            return set;
        }

        internal static string ReadStringMember(object target, string memberName)
        {
            if (target == null || string.IsNullOrEmpty(memberName))
            {
                return null;
            }
            Type t = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo fi = t.GetField(memberName, flags);
            if (fi != null && fi.FieldType == typeof(string))
            {
                return fi.GetValue(target) as string;
            }
            PropertyInfo pi = t.GetProperty(memberName, flags);
            if (pi != null && pi.PropertyType == typeof(string) && pi.CanRead)
            {
                return pi.GetValue(target, null) as string;
            }
            return null;
        }

        internal static Transform ReadTransformMember(object target, string memberName)
        {
            if (target == null || string.IsNullOrEmpty(memberName))
            {
                return null;
            }
            Type t = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo fi = t.GetField(memberName, flags);
            if (fi != null && typeof(Transform).IsAssignableFrom(fi.FieldType))
            {
                return fi.GetValue(target) as Transform;
            }
            PropertyInfo pi = t.GetProperty(memberName, flags);
            if (pi != null && typeof(Transform).IsAssignableFrom(pi.PropertyType) && pi.CanRead)
            {
                return pi.GetValue(target, null) as Transform;
            }
            return null;
        }

#if OAS_VRCSDK3_AVATARS
        public static HashSet<string> CollectDescriptorProtectedBlendShapes(VRCAvatarDescriptor descriptor)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (descriptor == null)
            {
                return set;
            }

            if (descriptor.VisemeBlendShapes != null)
            {
                for (int i = 0; i < descriptor.VisemeBlendShapes.Length; i++)
                {
                    if (!string.IsNullOrEmpty(descriptor.VisemeBlendShapes[i]))
                    {
                        set.Add(descriptor.VisemeBlendShapes[i]);
                    }
                }
            }

            if (!string.IsNullOrEmpty(descriptor.MouthOpenBlendShapeName))
            {
                set.Add(descriptor.MouthOpenBlendShapeName);
            }

            var eyeMesh = descriptor.customEyeLookSettings.eyelidsSkinnedMesh;
            var eyeIndices = descriptor.customEyeLookSettings.eyelidsBlendshapes;
            if (eyeMesh != null && eyeMesh.sharedMesh != null && eyeIndices != null)
            {
                int count = eyeMesh.sharedMesh.blendShapeCount;
                for (int i = 0; i < eyeIndices.Length; i++)
                {
                    int idx = eyeIndices[i];
                    if (idx >= 0 && idx < count)
                    {
                        set.Add(eyeMesh.sharedMesh.GetBlendShapeName(idx));
                    }
                }
            }

            return set;
        }

        public static HashSet<string> CollectDescriptorProtectedParameters(VRCAvatarDescriptor descriptor)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (descriptor == null)
            {
                return set;
            }

            if (descriptor.expressionParameters != null && descriptor.expressionParameters.parameters != null)
            {
                var arr = descriptor.expressionParameters.parameters;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] != null && !string.IsNullOrEmpty(arr[i].name))
                    {
                        set.Add(arr[i].name);
                    }
                }
            }

            if (descriptor.expressionsMenu != null)
            {
                var visited = new HashSet<VRCExpressionsMenu>();
                CollectMenuParameters(descriptor.expressionsMenu, visited, set);
            }

            return set;
        }

        private static void CollectMenuParameters(
            VRCExpressionsMenu menu,
            HashSet<VRCExpressionsMenu> visited,
            HashSet<string> outParams)
        {
            if (menu == null || !visited.Add(menu) || menu.controls == null)
            {
                return;
            }

            for (int i = 0; i < menu.controls.Count; i++)
            {
                var ctrl = menu.controls[i];
                if (ctrl == null)
                {
                    continue;
                }
                if (ctrl.parameter != null && !string.IsNullOrEmpty(ctrl.parameter.name))
                {
                    outParams.Add(ctrl.parameter.name);
                }
                if (ctrl.subParameters != null)
                {
                    for (int j = 0; j < ctrl.subParameters.Length; j++)
                    {
                        if (ctrl.subParameters[j] != null && !string.IsNullOrEmpty(ctrl.subParameters[j].name))
                        {
                            outParams.Add(ctrl.subParameters[j].name);
                        }
                    }
                }
                if (ctrl.subMenu != null)
                {
                    CollectMenuParameters(ctrl.subMenu, visited, outParams);
                }
            }
        }
#endif
    }
}
