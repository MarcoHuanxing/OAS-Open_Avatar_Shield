using System;
using System.IO;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor.Inspector
{
    [CustomEditor(typeof(AvatarShieldConfig))]
    public sealed class AvatarShieldConfigEditor : UnityEditor.Editor
    {
        private static readonly string[] ModeLabels =
        {
            "双对称 OSC 加密（推荐 · 56-bit 密钥不入包）",
            "离线映射表模式（v0.1 · 无需外部 OSC 助手）"
        };

        private static readonly string[] LockedModeLabels =
        {
            "崩碎网格态（未解锁显示打乱刺猬 · 0 额外同步比特）",
            "替代模型 + 浮动进度条（未解锁隐藏真身 · +8 同步比特）"
        };

        private bool _foldCore = true;
        private bool _foldMeshTex = true;
        private bool _foldMeme = true;
        private bool _foldAdvanced = false;
        private bool _showPassphrase = false;
        private string _vaultVerifyStatus = null;
        private bool _vaultVerifyOk = false;

        public override void OnInspectorGUI()
        {
            var config = (AvatarShieldConfig)target;
            if (config == null || config.options == null)
            {
                DrawDefaultInspector();
                return;
            }

            serializedObject.Update();
            SerializedProperty opt = serializedObject.FindProperty("options");

            EditorGUILayout.LabelField("OpenAvatarShield v0.3 · 零 CRT 无损保护插件", EditorStyles.boldLabel);

            string bpId = AvatarShieldPlugin.ResolveBlueprintId(config.gameObject, config.options);
            ShieldMode mode = config.options.mode;

            int compatibleCount = 0;
            int totalRenderers = 0;
            int lilToonMaterialCount = 0;
            var renderers = config.GetComponentsInChildren<Renderer>(includeInactive: true);
            foreach (var r in renderers)
            {
                if (IsInspectorExcludedRenderer(r, config.options))
                {
                    continue;
                }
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

            // ---- Live Status Box ----
            if (mode == ShieldMode.OscDualSymmetric)
            {
                int syncBits = config.options.injectFxLayer
                    ? (config.options.lockedMode == LockedPresentationMode.FallbackAndProgressBar ? 72 : 64)
                    : 0;
                string statusText =
                    $"加密模式: 双对称 OSC XTEA（密钥仅存本地，绝不写进 .vrca）\n" +
                    $"未解锁形态: {(config.options.lockedMode == LockedPresentationMode.FallbackAndProgressBar ? "替代模型 + 浮动进度条" : "崩碎网格态")}\n" +
                    $"蓝图 ID (进游戏由 /avatar/change 实时校验): {bpId}\n" +
                    $"同步参数开销: {syncBits} / 256 bits | 贴图加密: {(config.options.encryptMainTextures ? "已开启" : "关闭")}\n" +
                    $"显存开销: 0 CRT · 0 LUT 贴图 (0 KB 额外显存)\n" +
                    $"兼容渲染器: {compatibleCount} / {totalRenderers}";

                EditorGUILayout.HelpBox(statusText, compatibleCount > 0 ? MessageType.Info : MessageType.Warning);
            }
            else
            {
                var previewSecrets = KeyDerivation.DeriveBuildSecrets(bpId, config.options.customSalt);
                string statusText =
                    $"加密模式: 离线映射表模式（v0.1 兼容 · 无需开 OSC 助手）\n" +
                    $"蓝图 ID (构建期派生密钥): {bpId}\n" +
                    $"派生 8-bit 密钥预览: {previewSecrets.TargetKey} (范围 1..255)\n" +
                    $"同步参数开销: {(config.options.injectFxLayer ? "8 / 256 bits (1 个 Int)" : "0 / 256 bits")}\n" +
                    $"显存开销: 0 CRT (仅 1 张 4 KB 映射表贴图)\n" +
                    $"兼容渲染器: {compatibleCount} / {totalRenderers}";

                EditorGUILayout.HelpBox(statusText, compatibleCount > 0 ? MessageType.Info : MessageType.Warning);
            }

            // ---- lilToon One-Click Helper ----
            if (LilToonAdapter.IsLilToonInstalled())
            {
                bool hasLilCompanion = LilToonAdapter.HasGeneratedCompanionShader(mode);
                EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                string lilLabel = hasLilCompanion
                    ? $"检测到原版 lilToon（命中 {lilToonMaterialCount} 个材质 · V4 已就绪）"
                    : $"检测到原版 lilToon（模型命中 {lilToonMaterialCount} 个材质）";
                EditorGUILayout.LabelField(lilLabel, EditorStyles.miniLabel);
                if (GUILayout.Button("生成 / 刷新 lilToon 附带着色器", GUILayout.Width(210)))
                {
                    int generated = LilToonAdapter.EnsureCompanionShadersGenerated(mode, forceRegenerate: true);
                    Debug.Log($"[OpenAvatarShield] 已为 {mode} 模式生成 {generated} 个 lilToon 附带着色器。");
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                EditorGUILayout.LabelField("先生成真实加密材质 (.mat)，构建时直接替换原材质", EditorStyles.miniLabel);
                if (GUILayout.Button("为此模型生成加密材质", GUILayout.Width(210)))
                {
                    if (!LilToonAdapter.HasGeneratedCompanionShader(mode))
                    {
                        LilToonAdapter.EnsureCompanionShadersGenerated(mode, forceRegenerate: true);
                    }
                    OasMaterialLibrary.GenerateForAvatar(config.gameObject, mode, regenerate: true);
                }
                EditorGUILayout.EndHorizontal();

                if (config.options.autoAdaptLilToon && lilToonMaterialCount > 0 && !hasLilCompanion)
                {
                    string health = LilToonAdapter.GetCompanionHealthSummary(mode);
                    string errMsg =
                        $"lilToon V4 附带着色器未就绪：{health}\n" +
                        "请先在 Edit Mode 点击上方「生成 / 刷新 lilToon 附带着色器」，确认 Console 打印「编译错误=0, 缺属性=0」后再进入 Play Mode 或上传。";
                    EditorGUILayout.HelpBox(errMsg, MessageType.Error);
                }
            }

            if (compatibleCount == 0 && totalRenderers > 0)
            {
                EditorGUILayout.HelpBox(
                    "当前模型还没有兼容着色器。若使用 lilToon 请勾选「自动无损适配原版 lilToon」并点上方生成按钮；其他着色器可勾选「不兼容材质自动换内置 Toon」。",
                    MessageType.Warning);
            }

            EditorGUILayout.Space(6);

            // ================================================================
            // Section 1: 基础与加密模式
            // ================================================================
            _foldCore = EditorGUILayout.Foldout(_foldCore, "一、基础与加密模式", true, EditorStyles.foldoutHeader);
            if (_foldCore)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "enabled", "启用保护", "构建/上传时是否启用 OpenAvatarShield 非破坏式保护。");

                SerializedProperty modeProp = opt.FindPropertyRelative("mode");
                int newMode = EditorGUILayout.Popup(
                    new GUIContent("加密模式", "双对称 OSC 模式密钥不入包；离线模式无需外部程序。"),
                    modeProp.enumValueIndex,
                    ModeLabels);
                modeProp.enumValueIndex = newMode;

                if (newMode == (int)ShieldMode.OscDualSymmetric)
                {
                    // Password-masked EditorPrefs passphrase (never serialized into scene/prefab)
                    string savedPass = EditorPrefs.GetString(AvatarShieldPlugin.EditorPrefsPassphraseKey, string.Empty);
                    EditorGUILayout.BeginHorizontal();
                    EditorGUI.BeginChangeCheck();
                    var passLabel = new GUIContent("本地密钥库口令 (仅存本机)", "用于加密 vault.oas.json，绝不写入场景或 .vrca。");
                    string newPass = _showPassphrase
                        ? EditorGUILayout.TextField(passLabel, savedPass)
                        : EditorGUILayout.PasswordField(passLabel, savedPass);
                    if (EditorGUI.EndChangeCheck())
                    {
                        EditorPrefs.SetString(AvatarShieldPlugin.EditorPrefsPassphraseKey, newPass ?? string.Empty);
                        SerializedProperty legacyPassProp = opt.FindPropertyRelative("vaultPassphrase");
                        if (legacyPassProp != null && !string.IsNullOrEmpty(legacyPassProp.stringValue))
                        {
                            legacyPassProp.stringValue = string.Empty;
                        }
                        _vaultVerifyStatus = null;
                    }
                    _showPassphrase = GUILayout.Toggle(_showPassphrase, "显示", "Button", GUILayout.Width(48));
                    EditorGUILayout.EndHorizontal();

                    string effectivePass = !string.IsNullOrEmpty(newPass) ? newPass : config.options.vaultPassphrase;
                    if (string.IsNullOrEmpty(newPass) && !string.IsNullOrEmpty(config.options.vaultPassphrase))
                    {
                        EditorGUILayout.HelpBox("检测到旧版场景内残留口令，建议在上方重新输入口令以清理旧数据并统一保存到本机 EditorPrefs。", MessageType.Warning);
                    }
                    else if (string.IsNullOrEmpty(effectivePass))
                    {
                        EditorGUILayout.HelpBox("请先在上方密码框输入一个本地密钥库口令（正式上传必填；Play Mode 预览留空会使用临时内存密钥）。", MessageType.Warning);
                    }

                    SerializedProperty vaultPathProp = opt.FindPropertyRelative("vaultFilePath");
                    if (vaultPathProp != null)
                    {
                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.PropertyField(
                            vaultPathProp,
                            new GUIContent("密钥库保存路径", "相对 Unity 工程根目录或绝对路径（放到 Assets 内也可，不会被编译进 .vrca）。"));
                        if (GUILayout.Button("选择...", GUILayout.Width(56)))
                        {
                            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                            string currentResolved = VaultCrypto.ResolveSafeVaultPath(vaultPathProp.stringValue);
                            string initDir = Path.GetDirectoryName(currentResolved);
                            if (string.IsNullOrEmpty(initDir) || !Directory.Exists(initDir))
                            {
                                initDir = projectRoot;
                            }
                            string picked = EditorUtility.SaveFilePanel(
                                "选择 OpenAvatarShield 密钥库保存位置",
                                initDir,
                                "vault.oas.json",
                                "json");
                            if (!string.IsNullOrEmpty(picked))
                            {
                                string fullPicked = Path.GetFullPath(picked);
                                string rootWithSep = projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                    + Path.DirectorySeparatorChar;
                                if (fullPicked.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                                {
                                    vaultPathProp.stringValue = fullPicked.Substring(rootWithSep.Length).Replace('\\', '/');
                                }
                                else
                                {
                                    vaultPathProp.stringValue = fullPicked;
                                }
                                _vaultVerifyStatus = null;
                            }
                        }
                        if (GUILayout.Button("验证", GUILayout.Width(48)))
                        {
                            string resolvedCheck = VaultCrypto.ResolveSafeVaultPath(vaultPathProp.stringValue);
                            _vaultVerifyOk = VaultCrypto.VerifyVaultFile(
                                resolvedCheck,
                                effectivePass,
                                out _,
                                out _,
                                out _vaultVerifyStatus);
                        }
                        EditorGUILayout.EndHorizontal();

                        if (!string.IsNullOrEmpty(_vaultVerifyStatus))
                        {
                            EditorGUILayout.HelpBox(_vaultVerifyStatus, _vaultVerifyOk ? MessageType.Info : MessageType.Warning);
                        }

                        string resolvedVault = VaultCrypto.ResolveSafeVaultPath(vaultPathProp.stringValue);
                        if (VaultCrypto.IsInsideResources(resolvedVault))
                        {
                            EditorGUILayout.HelpBox(
                                $"实际保存位置: {resolvedVault}\n路径位于 Resources 文件夹下，建议移出 Resources 以免被打包。",
                                MessageType.Warning);
                        }
                        else if (VaultCrypto.IsInsideAssets(resolvedVault))
                        {
                            EditorGUILayout.HelpBox(
                                $"实际保存位置: {resolvedVault}\n位于 Assets 内：未被引用的 .json 不会被编译进 .vrca；分享整个工程或传 Git 时注意排除。",
                                MessageType.Info);
                        }
                        else
                        {
                            EditorGUILayout.LabelField($"实际保存位置: {resolvedVault}", EditorStyles.miniLabel);
                        }
                    }

                    SerializedProperty lockedProp = opt.FindPropertyRelative("lockedMode");
                    int newLocked = EditorGUILayout.Popup(
                        new GUIContent("未解锁展示形态", "决定别人未收到解密密钥时看到的是崩碎模型，还是替代模型+进度条。"),
                        lockedProp.enumValueIndex,
                        LockedModeLabels);
                    lockedProp.enumValueIndex = newLocked;

                    if (newLocked == (int)LockedPresentationMode.FallbackAndProgressBar)
                    {
                        EditorGUI.indentLevel++;
                        DrawProp(opt, "fallbackReplacementObject", "替代模型对象（可选）", "可拖入 Avatar 下的子物体，或直接拖入 Project 里的 Prefab/FBX；替代模型会自动排除，绝不打乱网格。");
                        DrawProp(opt, "useDefaultVrcRobotFallback", "未指定时默认使用 VRC 机器人", "替代模型留空时，自动加载 VRChat SDK 内置默认机器人（若未导入示例包则生成内置简化机器人），且自动排除网格打乱。");

                        if (config.options.fallbackReplacementObject != null)
                        {
                            EditorGUILayout.HelpBox(
                                $"当前替代模型：{config.options.fallbackReplacementObject.name}（已自动排除，不会被打乱网格或重命名）",
                                MessageType.Info);
                        }
                        else if (config.options.useDefaultVrcRobotFallback)
                        {
                            string vrcRobotPath = FallbackRobotBuilder.FindVrcDefaultRobotAssetPath();
                            string robotHint = !string.IsNullOrEmpty(vrcRobotPath)
                                ? $"默认替代模型：已检测到 VRC 官方机器人 ({vrcRobotPath})，构建时自动挂载且排除网格打乱。"
                                : "默认替代模型：内置简化版 VRC 机器人（工程未含 SDK 示例机器人时自动生成，且排除网格打乱）。";
                            EditorGUILayout.HelpBox(robotHint, MessageType.Info);
                        }

                        DrawProp(opt, "autoCreateProgressBar", "自动生成头顶进度条", "自动在模型上方生成一个发光解密进度条，解锁时平滑推满 0%→100%。");
                        DrawProp(opt, "customProgressBarRenderer", "自定义进度条渲染器", "可选：拖入你自己的带 _OasProgress 材质的渲染器以替代默认进度条。");
                        if (config.options.autoCreateProgressBar && config.options.customProgressBarRenderer == null)
                        {
                            DrawProp(opt, "progressBarLocalOffset", "进度条相对位置", "自动生成进度条相对 Avatar 根节点的局部偏移（米）。");
                            DrawProp(opt, "progressBarSize", "进度条宽高尺寸", "自动生成进度条的宽和高（米）。");
                        }
                        EditorGUI.indentLevel--;
                    }

                    DrawProp(opt, "allowPlayModeLocalUnlock", "允许 Play Mode 本地预览解锁", "仅在 Unity 编辑器按 Play 时本地自动解锁预览；正式上传 VRChat 时强制锁定为 0，绝不泄露密钥。");
                }

                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ================================================================
            // Section 2: 网格、着色器与贴图加密
            // ================================================================
            _foldMeshTex = EditorGUILayout.Foldout(_foldMeshTex, "二、网格、着色器与贴图设置", true, EditorStyles.foldoutHeader);
            if (_foldMeshTex)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "autoAdaptLilToon", "自动无损适配原版 lilToon（推荐）", "上传时自动把原版 lilToon 材质无损切到附带着色器，保留全部 700+ 属性，原工程零改动。");
                DrawProp(opt, "autoSwapUnsupportedShaders", "不兼容材质自动换内置 Toon", "如果模型上有非 lilToon 且未接入头文件的材质，构建时自动替换为内置 OpenAvatarShield Toon。");

                if (mode == ShieldMode.OscDualSymmetric)
                {
                    DrawProp(opt, "encryptMainTextures", "开启 0-CRT 分块贴图加密", "对内置 Toon 等声明 _OasTexEncrypted 的材质主贴图做 16×16 Feistel 洗牌与 RGB 置乱（不影响 lilToon）。");
                }

                DrawProp(opt, "scrambleAmplitude", "刚性顶点打乱幅度（米）", "未解锁时网格顶点在局部切线空间炸开的幅度，默认 0.35 米。");
                DrawProp(opt, "maxJointLbsError", "关节 90° 弯曲误差上限（米）", "解析限幅保护，默认 0.001 米（1 毫米），保证弯胳膊弯腿绝不出现裂缝。");
                DrawProp(opt, "rigidVerticesOnly", "仅打乱单骨骼刚性顶点", "开启后跳过多骨骼过渡关节，关节误差严格为 0。");
                DrawProp(opt, "includeStaticMeshRenderers", "同时保护静态 MeshRenderer", "除 SkinnedMeshRenderer 外，也对挂在身上的静态刚体配饰做打乱。");
                DrawProp(opt, "metadataUvChannel", "元数据写入的 UV 通道", "默认 UV3（同时写入 UV4 兼容 lilToon 的 float2），一般无需修改。");
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ================================================================
            // Section 3: 整活模式：棍木字符串替换
            // ================================================================
            _foldMeme = EditorGUILayout.Foldout(_foldMeme, "三、整活模式：棍木字符串替换（保留 MMD/基础形态键）", true, EditorStyles.foldoutHeader);
            if (_foldMeme)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "enableMemeNameObfuscation", "开启「棍木」整活替换", "把自定义形态键、非骨骼子物体与克隆资产名替换成棍木混合串，同时自动重写动画曲线。");

                if (config.options.enableMemeNameObfuscation)
                {
                    DrawProp(opt, "memeTokensCsv", "词元池（英文逗号分隔）", "默认 棍,木,棍木,木棍，可自由替换成任意整活词汇。");
                    DrawProp(opt, "memeNameTokenLength", "每条名称拼接词元数", "每个混淆名称由多少个词元随机拼成（4~24）。");
                    DrawProp(opt, "preserveMmdBlendShapes", "保留 MMD 形态键（148 个）", "保留 あ/い/まばたき/笑い/ウィンク 等全部规范 MMD 表情键，跳舞不坏。");
                    DrawProp(opt, "preserveBaseVisemeAndEyelidBlendShapes", "保留基础口型与眨眼形态键", "保留 VRCAvatarDescriptor 绑定的口型/眨眼与 vrc.v_* / Basis 形态键。");
                    DrawProp(opt, "preserveMmdBodyObject", "保留 Body 物体原名", "保证 MMD 舞蹈世界能正常识别 Body 网格。");
                    DrawProp(opt, "memeObfuscateBlendShapes", "替换自定义形态键名", "将白名单之外的自定义形态键重命名为棍木串，并同步更新 AnimationClip。");
                    DrawProp(opt, "memeObfuscateNonBoneObjects", "替换非骨骼子物体名", "保留全部 Humanoid 骨骼与 Body，仅替换其余配饰/子物体名。");
                    DrawProp(opt, "memeObfuscateAssetNames", "替换克隆资产名", "将构建副本的 Mesh / Material / Clip / Controller 资产名改为棍木串。");

                    var sampleGen = new MemeNameObfuscatePass.MemeNameGenerator(0x47554E4D55UL, config.options.memeTokensCsv, config.options.memeNameTokenLength);
                    EditorGUILayout.HelpBox($"效果预览：{sampleGen.NextUnique()}  /  {sampleGen.NextUnique()}", MessageType.None);
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ================================================================
            // Section 4: 高级设置（默认折叠）
            // ================================================================
            _foldAdvanced = EditorGUILayout.Foldout(_foldAdvanced, "四、高级设置（蓝图 / 路径 / FX / 排除项）", true, EditorStyles.foldoutHeader);
            if (_foldAdvanced)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "bindBlueprintId", "绑定蓝图 ID", "读取 PipelineManager.blueprintId 作为密钥库索引（OSC 模式）或密钥种子（离线模式）。");
                DrawProp(opt, "overrideBlueprintId", "手动指定蓝图 ID（可选）", "留空则自动读取 PipelineManager；尚未上传过的新模型可临时填测试 ID。");
                DrawProp(opt, "injectFxLayer", "自动注入 FX 控制层与同步参数", "保持开启即可，否则着色器无法在运行时收到解锁密钥。");
                DrawProp(opt, "randomizeParameterNames", "参数名附加随机哈希后缀", "默认关闭以保持稳定参数名 OAS_K_0..7；开启后每次重传都会改参数名，进游戏须点 Action Menu → Options → OSC → Reset Config。");

                if (mode == ShieldMode.OscDualSymmetric)
                {
                    DrawProp(opt, "oscParamPrefix", "OSC 参数名前缀", "生成 8 个 Float 参数 <前缀>0..7，默认 OAS_K_。");
                }
                else
                {
                    DrawProp(opt, "customSalt", "附加随机盐值（离线模式）", "混入离线模式 SHA-256 派生的额外盐值。");
                    DrawProp(opt, "keyParameterName", "8-bit Int 参数名（离线模式）", "取消随机后缀时使用的固定参数名。");
                }

                DrawProp(opt, "excludedRenderers", "排除不保护的渲染器列表", "拖入这里面的网格不会被加密打乱，适合特效/透明片等特殊物体。");
                EditorGUI.indentLevel--;
            }

            serializedObject.ApplyModifiedProperties();
        }

        private static bool IsInspectorExcludedRenderer(Renderer r, ShieldOptions options)
        {
            if (r == null || options == null) return true;
            if (options.fallbackReplacementObject != null &&
                options.fallbackReplacementObject.scene.IsValid() &&
                r.transform.IsChildOf(options.fallbackReplacementObject.transform))
            {
                return true;
            }
            if (options.customProgressBarRenderer != null &&
                r.transform.IsChildOf(options.customProgressBarRenderer.transform))
            {
                return true;
            }
            if (options.excludedRenderers != null)
            {
                for (int i = 0; i < options.excludedRenderers.Length; i++)
                {
                    if (options.excludedRenderers[i] == r)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void DrawProp(SerializedProperty parent, string name, string label, string tooltip)
        {
            SerializedProperty prop = parent.FindPropertyRelative(name);
            if (prop != null)
            {
                EditorGUILayout.PropertyField(prop, new GUIContent(label, tooltip), includeChildren: true);
            }
        }
    }
}
