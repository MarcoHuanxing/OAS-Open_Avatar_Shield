using System;
using System.Collections.Generic;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Canonical MMD BlendShape vocabulary and VRChat Base Viseme/Eyelid BlendShape detector
    /// so fun/meme obfuscation NEVER breaks MMD Dance Worlds, LipSync, or Eye Look.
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

        public static bool IsMmdBlendShape(string name)
        {
            return !string.IsNullOrEmpty(name) && MmdBlendShapes.Contains(name);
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
#endif
    }
}
