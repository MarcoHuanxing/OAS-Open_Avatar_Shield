using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor.Inspector
{
    [CustomEditor(typeof(AvatarShieldConfig))]
    public sealed class AvatarShieldConfigEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var config = (AvatarShieldConfig)target;
            if (config == null || config.options == null)
            {
                DrawDefaultInspector();
                return;
            }

            serializedObject.Update();

            EditorGUILayout.LabelField("OpenAvatarShield (MIT · Zero-CRT NDMF)", EditorStyles.boldLabel);

            string bpId = AvatarShieldPlugin.ResolveBlueprintId(config.gameObject, config.options);
            var previewSecrets = KeyDerivation.DeriveBuildSecrets(bpId, config.options.customSalt);

            int compatibleCount = 0;
            int totalRenderers = 0;
            var renderers = config.GetComponentsInChildren<Renderer>(includeInactive: true);
            foreach (var r in renderers)
            {
                if (r is SkinnedMeshRenderer || (config.options.includeStaticMeshRenderers && r is MeshRenderer))
                {
                    totalRenderers++;
                    if (MeshScramblePass.IsRendererSupported(r, config.options.autoSwapUnsupportedShaders))
                    {
                        compatibleCount++;
                    }
                }
            }

            string statusText =
                $"Blueprint ID (构建期绑定): {bpId}\n" +
                $"派生 8-bit 密钥 (Preview Key): {previewSecrets.TargetKey} (范围 1..255)\n" +
                $"同步参数开销 (Sync Budget): {(config.options.injectFxLayer ? "8 / 256 bits (1 Int)" : "0 / 256 bits")}\n" +
                $"CRT 显存开销: 0 CRTs (仅 1 张 4 KB 256x1 LUT)\n" +
                $"兼容渲染器 (Compatible Renderers): {compatibleCount} / {totalRenderers}";

            EditorGUILayout.HelpBox(statusText, compatibleCount > 0 ? MessageType.Info : MessageType.Warning);

            if (compatibleCount == 0 && totalRenderers > 0)
            {
                EditorGUILayout.HelpBox(
                    "当前没有材质声明 _OasPermLUT 属性。请在着色器中 #include OpenAvatarShield.hlsl，" +
                    "使用内置 OpenAvatarShield/Toon，或勾选 autoSwapUnsupportedShaders。",
                    MessageType.Warning);
            }

            EditorGUILayout.Space(4);
            SerializedProperty optionsProp = serializedObject.FindProperty("options");
            EditorGUILayout.PropertyField(optionsProp, includeChildren: true);

            EditorGUILayout.Space(4);
            EditorGUILayout.HelpBox(
                "安全边界说明：VRChat Avatars 3.0 运行时无法在 Shader 中读取实时 blueprintId，" +
                "本插件在 NDMF 构建期按 blueprintId 派生独立密钥与 256 项混乱映射表，" +
                "定位为低开销防初级静态解包混淆器（非密码学不可逆加密）。",
                MessageType.None);

            serializedObject.ApplyModifiedProperties();
        }
    }
}
