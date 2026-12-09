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

            EditorGUILayout.LabelField("OpenAvatarShield v0.3-dev (MIT · Zero-CRT NDMF)", EditorStyles.boldLabel);

            string bpId = AvatarShieldPlugin.ResolveBlueprintId(config.gameObject, config.options);
            ShieldMode mode = config.options.mode;

            int compatibleCount = 0;
            int totalRenderers = 0;
            int lilToonMaterialCount = 0;
            var renderers = config.GetComponentsInChildren<Renderer>(includeInactive: true);
            foreach (var r in renderers)
            {
                if (r is SkinnedMeshRenderer || (config.options.includeStaticMeshRenderers && r is MeshRenderer))
                {
                    totalRenderers++;
                    if (MeshScramblePass.IsRendererSupported(r, mode, config.options.autoSwapUnsupportedShaders, config.options.autoAdaptLilToon))
                    {
                        compatibleCount++;
                    }
                    var mats = r.sharedMaterials;
                    if (mats != null)
                    {
                        for (int i = 0; i < mats.Length; i++)
                        {
                            if (mats[i] != null && LilToonAdapter.IsStockLilToonShader(mats[i].shader))
                            {
                                lilToonMaterialCount++;
                            }
                        }
                    }
                }
            }

            if (mode == ShieldMode.OscDualSymmetric)
            {
                int syncBits = config.options.injectFxLayer
                    ? (config.options.lockedMode == LockedPresentationMode.FallbackAndProgressBar ? 72 : 64)
                    : 0;
                string statusText =
                    $"当前模式: OscDualSymmetric（双对称加密 · 56-bit OSC 密钥不入包）\n" +
                    $"未解密形态: {(config.options.lockedMode == LockedPresentationMode.FallbackAndProgressBar ? "替代模型 + 浮动进度条" : "崩碎网格态")}\n" +
                    $"Blueprint ID (运行时由 /avatar/change 校验): {bpId}\n" +
                    $"同步参数开销: {syncBits} / 256 bits | 0-CRT 贴图加密: {(config.options.encryptMainTextures ? "已开启" : "关闭")}\n" +
                    $"CRT / LUT 显存开销: 0 CRTs · 0 LUTs (0 KB 额外显存)\n" +
                    $"兼容渲染器: {compatibleCount} / {totalRenderers}";

                EditorGUILayout.HelpBox(statusText, compatibleCount > 0 ? MessageType.Info : MessageType.Warning);

                if (config.options.enableMemeNameObfuscation)
                {
                    var sampleGen = new MemeNameObfuscatePass.MemeNameGenerator(0x47554E4D55UL, config.options.memeTokensCsv, config.options.memeNameTokenLength);
                    EditorGUILayout.HelpBox(
                        $"整活字符串预览 (保留 MMD 与基础形态键): {sampleGen.NextUnique()} / {sampleGen.NextUnique()}",
                        MessageType.None);
                }

                // Password-masked EditorPrefs passphrase helper (never serialized into scene/prefab)
                EditorGUILayout.Space(2);
                string savedPass = EditorPrefs.GetString(AvatarShieldPlugin.EditorPrefsPassphraseKey, string.Empty);
                EditorGUI.BeginChangeCheck();
                string newPass = EditorGUILayout.PasswordField(
                    new GUIContent("本地密钥库口令 (EditorPrefs)", "用于加密项目根目录外的 vault.oas.json，不会写入场景或 .vrca"),
                    savedPass);
                if (EditorGUI.EndChangeCheck())
                {
                    EditorPrefs.SetString(AvatarShieldPlugin.EditorPrefsPassphraseKey, newPass ?? string.Empty);
                }

                if (string.IsNullOrEmpty(newPass) && string.IsNullOrEmpty(config.options.vaultPassphrase))
                {
                    EditorGUILayout.HelpBox(
                        "请先设置本地密钥库口令（上方密码框），构建时会将随机 56-bit 密钥加密写入项目根目录外的 vault.oas.json。",
                        MessageType.Warning);
                }
            }
            else
            {
                var previewSecrets = KeyDerivation.DeriveBuildSecrets(bpId, config.options.customSalt);
                string statusText =
                    $"当前模式: OfflineLut（v0.1 离线兼容模式）\n" +
                    $"Blueprint ID (构建期绑定): {bpId}\n" +
                    $"派生 8-bit 密钥 (Preview Key): {previewSecrets.TargetKey} (1..255)\n" +
                    $"同步参数开销: {(config.options.injectFxLayer ? "8 / 256 bits (1 Int)" : "0 / 256 bits")}\n" +
                    $"CRT 显存开销: 0 CRTs (仅 4 KB 256x1 LUT)\n" +
                    $"兼容渲染器: {compatibleCount} / {totalRenderers}";

                EditorGUILayout.HelpBox(statusText, compatibleCount > 0 ? MessageType.Info : MessageType.Warning);
            }

            if (LilToonAdapter.IsLilToonInstalled())
            {
                EditorGUILayout.Space(2);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"lilToon 已检测到 (材质数: {lilToonMaterialCount})", EditorStyles.miniLabel);
                if (GUILayout.Button("生成 / 刷新 lilToon 附带着色器", GUILayout.Width(210)))
                {
                    int generated = LilToonAdapter.EnsureCompanionShadersGenerated(mode, forceRegenerate: true);
                    Debug.Log($"[OpenAvatarShield] Generated {generated} lilToon companion shader(s) for mode={mode}.");
                }
                EditorGUILayout.EndHorizontal();
            }

            if (compatibleCount == 0 && totalRenderers > 0)
            {
                string reqProp = MeshScramblePass.GetRequiredPropertyName(mode);
                EditorGUILayout.HelpBox(
                    $"当前没有材质声明 {reqProp} 属性。请按接入指南 #include 对应 HLSL 头文件，使用内置示例 Shader，或勾选 autoSwapUnsupportedShaders。",
                    MessageType.Warning);
            }

            EditorGUILayout.Space(4);
            SerializedProperty optionsProp = serializedObject.FindProperty("options");
            EditorGUILayout.PropertyField(optionsProp, includeChildren: true);

            serializedObject.ApplyModifiedProperties();
        }
    }
}
