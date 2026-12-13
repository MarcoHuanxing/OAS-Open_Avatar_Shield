using System.IO;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor.Inspector
{
    [CustomEditor(typeof(AvatarShieldConfig))]
    public sealed class AvatarShieldConfigEditor : UnityEditor.Editor
    {
        private static readonly string[] SyncProtocolLabels =
        {
            "同步直传模式 (64 bits · 瞬时解锁，0 延迟)",
            "异步时分复用模式 (20 bits · 节省 44 bits，0-CRT AAP 锁存)"
        };

        private static readonly string[] LockedModeLabels =
        {
            "崩碎网格态（未解锁显示打乱刺猬 · 0 额外同步比特）",
            "替代模型 + 浮动进度条（未解锁隐藏真身 · 仅 +1 同步比特，内置进度动画）"
        };

        private bool _foldCore = true;
        private bool _foldMeshTex = true;
        private bool _foldMeme = false;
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

            EditorGUILayout.LabelField("OpenAvatarShield · 零 CRT 无损保护插件 (v1.0.0)", EditorStyles.boldLabel);

            string bpId = AvatarShieldPlugin.ResolveBlueprintId(config.gameObject, config.options);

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
                    if (MeshScramblePass.IsRendererSupported(r, config.options.autoSwapUnsupportedShaders, config.options.autoAdaptLilToon))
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
            bool isAsync20 = config.options.syncProtocolMode == OscSyncProtocolMode.Async20Tdm;
            int syncBits = 0;
            if (config.options.injectFxLayer)
            {
                syncBits = isAsync20
                    ? 20
                    : (config.options.lockedMode == LockedPresentationMode.FallbackAndProgressBar ? 65 : 64);
            }
            string protoLabel = isAsync20
                ? "56-bit OSC XTEA · 20-bit 异步 TDM (0-CRT AAP 锁存)"
                : "56-bit OSC XTEA · 64-bit 同步直传";
            bool hasOfficialAvtr = XteaCipher.IsOfficialBlueprintId(bpId);
            string avtrSaltText = !config.options.bindBlueprintSalt
                ? "关闭"
                : (hasOfficialAvtr ? $"已绑定 ({bpId})" : "待空包预上传获取官方 avtr_ ID");
            string statusText =
                $"加密方案: {protoLabel}（密钥仅存本地密钥库，绝不写进 .vrca）\n" +
                $"未解锁形态: {(config.options.lockedMode == LockedPresentationMode.FallbackAndProgressBar ? "替代模型 + 浮动进度条" : "崩碎网格态")}\n" +
                $"蓝图 ID / avtr_ 加盐: {avtrSaltText}\n" +
                $"同步参数开销: {syncBits} / 256 bits | 贴图加密: {(config.options.encryptMainTextures ? "已开启" : "关闭")} | UV0/材质混淆: {(config.options.encryptMeshUv0 || config.options.obfuscateMaterialParams ? "已开启" : "关闭")} | 棍木混淆: {(config.options.enableMemeNameObfuscation ? "已开启" : "关闭")}\n" +
                $"显存开销: 0 CRT · 0 LUT 贴图 (0 KB 额外显存)\n" +
                $"兼容渲染器: {compatibleCount} / {totalRenderers}";

            EditorGUILayout.HelpBox(statusText, compatibleCount > 0 ? MessageType.Info : MessageType.Warning);

            if (config.options.bindBlueprintId && config.options.bindBlueprintSalt && !hasOfficialAvtr)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.HelpBox(
                    "新模型尚未分配官方 avtr_ 蓝图 ID：\n" +
                    "开启「新模型空包预上传」后，第 1 次在 VRChat SDK 点 Build & Publish 会自动上传极小空壳占位包（绝不泄露真实模型）以获取官方 avtr_ ID；\n" +
                    "上传完成并自动填入 PipelineManager.blueprintId 后，再点第 2 次 Build & Publish 即可使用 avtr_ 加盐加密上传完整模型。",
                    MessageType.Warning);
                if (GUILayout.Button("打开 VRChat SDK 面板（先空包预上传获取 avtr_ ID）"))
                {
                    BlueprintPreRegisterHelper.OpenVrcSdkControlPanel();
                }
                EditorGUILayout.EndVertical();
            }

            // ---- lilToon One-Click Helper ----
            if (LilToonAdapter.IsLilToonInstalled())
            {
                bool hasLilCompanion = LilToonAdapter.HasGeneratedCompanionShader();
                EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                string lilLabel = hasLilCompanion
                    ? $"检测到原版 lilToon（命中 {lilToonMaterialCount} 个材质 · 已就绪）"
                    : $"检测到原版 lilToon（模型命中 {lilToonMaterialCount} 个材质）";
                EditorGUILayout.LabelField(lilLabel, EditorStyles.miniLabel);
                if (GUILayout.Button("生成 / 刷新 lilToon 附带着色器", GUILayout.Width(210)))
                {
                    int generated = LilToonAdapter.EnsureCompanionShadersGenerated();
                    Debug.Log($"[OpenAvatarShield] 已生成 {generated} 个 lilToon 附带着色器。");
                }
                EditorGUILayout.EndHorizontal();

                if (config.options.autoAdaptLilToon && lilToonMaterialCount > 0 && !hasLilCompanion)
                {
                    string health = LilToonAdapter.GetCompanionHealthSummary();
                    string errMsg =
                        $"lilToon 附带着色器未就绪：{health}\n" +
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
            // Section 1: 基础与密钥库设置
            // ================================================================
            _foldCore = EditorGUILayout.Foldout(_foldCore, "一、基础与密钥库设置", true, EditorStyles.foldoutHeader);
            if (_foldCore)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "enabled", "启用保护", "构建/上传时是否启用 OpenAvatarShield 非破坏式保护。");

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
                    _vaultVerifyStatus = null;
                }
                _showPassphrase = GUILayout.Toggle(_showPassphrase, "显示", "Button", GUILayout.Width(48));
                EditorGUILayout.EndHorizontal();

                if (string.IsNullOrEmpty(newPass))
                {
                    EditorGUILayout.HelpBox("请先在上方密码框输入本地密钥库口令（正式上传必填；Play Mode 预览留空会使用临时内存密钥）。", MessageType.Warning);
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
                            if (fullPicked.StartsWith(rootWithSep, System.StringComparison.OrdinalIgnoreCase))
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
                            newPass,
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

                SerializedProperty protoProp = opt.FindPropertyRelative("syncProtocolMode");
                if (protoProp != null)
                {
                    int newProto = EditorGUILayout.Popup(
                        new GUIContent("同步协议模式", "64-bit 瞬时解锁；20-bit 异步 TDM 节省 44 bits（约 2 秒完成 4 帧解锁，后台轮播支持迟到玩家，Fallback 进度条 0 额外比特）。"),
                        protoProp.enumValueIndex,
                        SyncProtocolLabels);
                    protoProp.enumValueIndex = newProto;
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
                    DrawProp(opt, "autoMergeFallbackArmature", "自动合并替代模型骨骼（MA Merge Armature）", "当替代模型为完整人形骨架（如 VRC 默认机器人或人形 Prefab）时，自动通过 Modular Avatar Merge Armature 合并骨骼（未安装 MA 时自动使用内置 Humanoid 骨骼合并）。");

                    if (config.options.fallbackReplacementObject != null)
                    {
                        EditorGUILayout.HelpBox(
                            $"当前替代模型：{config.options.fallbackReplacementObject.name}（已自动排除，不会被打乱网格）",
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

                    if (config.options.autoMergeFallbackArmature)
                    {
                        string maHint = FallbackRobotBuilder.IsModularAvatarInstalled()
                            ? "骨骼合并：已检测到 Modular Avatar，将在 Transforming 阶段自动对齐人形骨骼名并挂载 MA Merge Armature。"
                            : "骨骼合并：未检测到 Modular Avatar，构建时将自动使用内置 Humanoid 骨骼合并绑定替代模型。";
                        EditorGUILayout.HelpBox(maHint, MessageType.Info);
                    }

                    DrawProp(opt, "autoCreateProgressBar", "自动生成头顶进度条", "自动在模型上方生成一个发光解密进度条，收到 1-bit Bool 解锁信号后由内置动画平滑推满 0%→100%。");
                    DrawProp(opt, "customProgressBarRenderer", "自定义进度条渲染器", "可选：拖入你自己的带 _OasProgress 材质的渲染器以替代默认进度条。");
                    DrawProp(opt, "progressBarDuration", "进度条动画时长（秒）", "收到 1-bit Unlock Bool 后内置进度条从 0% 推满 100% 再切换真身的时长。");
                    if (config.options.autoCreateProgressBar && config.options.customProgressBarRenderer == null)
                    {
                        DrawProp(opt, "progressBarLocalOffset", "进度条相对位置", "自动生成进度条相对 Avatar 根节点的局部偏移（米）。");
                        DrawProp(opt, "progressBarSize", "进度条宽高尺寸", "自动生成进度条的宽和高（米）。");
                    }
                    EditorGUI.indentLevel--;
                }

                DrawProp(opt, "allowPlayModeLocalUnlock", "允许 Play Mode 本地预览解锁", "仅在 Unity 编辑器按 Play 时本地自动解锁预览；正式上传 VRChat 时强制锁定为 0，绝不泄露密钥。");
                if (!config.options.allowPlayModeLocalUnlock)
                {
                    EditorGUILayout.HelpBox(
                        "提示：未勾选「允许 Play Mode 本地预览解锁」时，Unity Play Mode 下模型会保持加密炸刺态（用于预览未解锁效果）；如需预览解锁后的正常模型请勾选此项。",
                        MessageType.Info);
                }

                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ================================================================
            // Section 2: 网格、着色器与贴图设置
            // ================================================================
            _foldMeshTex = EditorGUILayout.Foldout(_foldMeshTex, "二、网格、着色器与贴图设置", true, EditorStyles.foldoutHeader);
            if (_foldMeshTex)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "autoAdaptLilToon", "自动无损适配原版 lilToon（推荐）", "构建时在内存中自动将原版 lilToon 材质无损切到附带着色器，保留全部属性，原工程零改动。");
                DrawProp(opt, "autoSwapUnsupportedShaders", "不兼容材质自动换内置 Toon", "如果模型上有非 lilToon 且未接入头文件的材质，构建时自动替换为内置 OpenAvatarShield Toon。");
                DrawProp(opt, "encryptMainTextures", "开启 0-CRT 分块贴图加密", "对 lilToon 附带着色器与内置 Toon 的主贴图做 16×16 Feistel 洗牌与 6 向 RGB 置乱（0 CRT）。");
                if (config.options.encryptMainTextures)
                {
                    EditorGUI.indentLevel++;
                    DrawProp(opt, "isolateMainTexSlot", "主贴图槽位隔离（防直接倒回原版 lilToon）", "将加密主贴图写入 _OasMainTex，原版 _MainTex 槽位仅放 16×16 占位噪点图。");
                    DrawProp(opt, "compressEncryptedTextures", "64 倍数贴图启用 DXT5 压缩", "将 64 倍数尺寸的加密贴图压缩为 DXT5（4×4 块与 16×16 Feistel 块严格对齐），避免显存膨胀。");
                    EditorGUI.indentLevel--;
                }
                DrawProp(opt, "encryptMeshUv0", "开启网格 UV0 顶点域加密（防倒回原版）", "使用 56-bit 密钥可逆加密顶点 UV0，倒回原版着色器会直接贴图错乱，解锁后无损还原。");
                DrawProp(opt, "obfuscateMaterialParams", "打乱未动画化的材质参数（_Color / _MainTex_ST）", "自动扫描跳过所有动画曲线涉及的属性，对其余静态 _Color 与 _MainTex_ST 做可逆混淆。");
                DrawProp(opt, "scrambleAmplitude", "刚性顶点打乱幅度（米）", "未解锁时网格顶点在局部切线空间炸开的幅度，默认 0.35 米。");
                DrawProp(opt, "maxJointLbsError", "关节 90° 弯曲误差上限（米）", "解析限幅保护，默认 0.001 米（1 毫米），保证弯胳膊弯腿绝不出现裂缝。");
                DrawProp(opt, "rigidVerticesOnly", "仅打乱单骨骼刚性顶点", "开启后跳过多骨骼过渡关节，关节误差严格为 0。");
                DrawProp(opt, "includeStaticMeshRenderers", "同时保护静态 MeshRenderer", "除 SkinnedMeshRenderer 外，也对挂在身上的静态刚体配饰做打乱。");
                DrawProp(opt, "metadataUvChannel", "元数据写入的 UV 通道", "默认 UV3（同时写入 UV4 兼容 lilToon 的 float2），一般无需修改。");
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ================================================================
            // Section 3: 棍木混淆（整活模式）
            // ================================================================
            _foldMeme = EditorGUILayout.Foldout(_foldMeme, "三、棍木混淆（全量整活命名混淆）", true, EditorStyles.foldoutHeader);
            if (_foldMeme)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "enableMemeNameObfuscation", "启用棍木名称混淆", "将非白名单的 BlendShape、非骨骼物体、动画层/状态/混合树、局部参数及克隆资产名全部混淆为棍木词组。");
                if (config.options.enableMemeNameObfuscation)
                {
                    DrawProp(opt, "memeSkipInPlayMode", "Play Mode 跳过棍木混淆（推荐）", "仅在正式上传 VRChat 时混淆，Play Mode 本地测试保持原名便于调试；取消勾选可本地预览。");
                    DrawProp(opt, "memeTokensCsv", "混淆词库（逗号分隔）", "默认：棍,木,棍木,木棍，可自由替换为任意整活词组。");
                    DrawProp(opt, "memeNameTokenLength", "单名称拼接词数", "每个混淆名称随机拼接的词数（4–24），保证全局唯一。");
                    DrawProp(opt, "memeObfuscateBlendShapes", "混淆 BlendShape 形态键", "自动同步重写所有动画曲线中的 blendShape.* 绑定。");
                    if (config.options.memeObfuscateBlendShapes)
                    {
                        EditorGUI.indentLevel++;
                        DrawProp(opt, "preserveMmdBlendShapes", "保留 148 个标准 MMD 表情键", "确保 MMD 舞蹈世界表情完全正常。");
                        DrawProp(opt, "preserveBaseVisemeAndEyelidBlendShapes", "保留 VRChat 口型 (Viseme) 与眨眼键", "确保 LipSync 与 Eye Look 完全正常。");
                        EditorGUI.indentLevel--;
                    }
                    DrawProp(opt, "memeObfuscateNonBoneObjects", "混淆非骨骼物体名", "自动保护 Humanoid 骨骼、蒙皮骨骼、PhysBone 根骨骼、AvatarMask 路径与替代模型，并重写动画路径。");
                    if (config.options.memeObfuscateNonBoneObjects)
                    {
                        EditorGUI.indentLevel++;
                        DrawProp(opt, "preserveMmdBodyObject", "保留名为 Body 的物体（MMD 兼容）", "确保 MMD 世界能找到 Body 渲染器。");
                        EditorGUI.indentLevel--;
                    }
                    DrawProp(opt, "memeObfuscateAnimatorInternals", "混淆动画层 / 状态机 / 状态 / 混合树名", "自动深拷贝所有 Playable Layer 控制器，绝不改动原工程资产。");
                    DrawProp(opt, "memeObfuscateAssetNames", "混淆网格 / 材质 / 贴图 / 动画片段 / 控制器资产名", "自动跳过 VRChat 内置 proxy_* 占位动画。");
                    DrawProp(opt, "memeObfuscateLocalParameters", "混淆局部非同步 Animator 参数", "严格保护 ExpressionParameters、菜单、VRChat 内置、PhysBone/Contact 与 OAS_* 参数。");
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(4);

            // ================================================================
            // Section 4: 高级设置（默认折叠）
            // ================================================================
            _foldAdvanced = EditorGUILayout.Foldout(_foldAdvanced, "四、高级设置（蓝图 / FX / 排除项）", true, EditorStyles.foldoutHeader);
            if (_foldAdvanced)
            {
                EditorGUI.indentLevel++;
                DrawProp(opt, "bindBlueprintId", "绑定蓝图 ID", "读取 PipelineManager.blueprintId 作为密钥库索引。");
                DrawProp(opt, "bindBlueprintSalt", "将 avtr_ 蓝图 ID 纳入加盐派生（推荐）", "通过 HMAC-SHA256 与公共盐/网格盐绑定官方 avtr_ ID，防止密钥复用导致跨模型泄露。");
                if (config.options.bindBlueprintSalt)
                {
                    EditorGUI.indentLevel++;
                    DrawProp(opt, "autoEmptyShellPreUpload", "新模型首次上传自动走空壳占位包", "未检测到官方 avtr_ ID 时，首次 Build & Publish 自动打包极小空壳包向 VRChat 申请 avtr_ ID，绝不上传真实模型资产。");
                    EditorGUI.indentLevel--;
                }
                DrawProp(opt, "overrideBlueprintId", "手动指定蓝图 ID（可选）", "留空则自动读取 PipelineManager；尚未上传过的新模型可临时填测试 ID。");
                DrawProp(opt, "injectFxLayer", "自动注入 FX 控制层与同步参数", "保持开启即可，否则着色器无法在运行时收到解锁密钥。");
                DrawProp(opt, "randomizeParameterNames", "参数名附加随机哈希后缀", "默认关闭以保持稳定参数名 OAS_K_0..7；开启后每次重传都会改参数名，进游戏须点 Action Menu → Options → OSC → Reset Config。");
                DrawProp(opt, "oscParamPrefix", "OSC 参数名前缀", "生成 8 个 Float 参数 <前缀>0..7，默认 OAS_K_。");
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
