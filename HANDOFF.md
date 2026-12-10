# OpenAvatarShield 技术交接文档与后续改进计划

> 更新时间：2026-12-10 | 分支：`develop` | 协议：MIT

---

## 1. 项目定位与环境路径

**OpenAvatarShield v0.3** 是一个面向 VRChat Avatar（Unity 2022.3 LTS + NDMF + VRCSDK3 + lilToon 2.3.2）的开源非破坏式模型保护插件与 Windows OSC 伴生助手：
- **核心架构**：双对称 **56-bit XTEA-64/128**（主推，密钥仅存本地加密密钥库，绝不写进 `.vrca`，运行时由 OSC 下发）+ v0.1 离线 8-bit LUT 兼容模式。
- **零显存垃圾开销**：**0 CRT**、**0 额外 LUT 贴图**（OSC 模式 0 KB 额外显存），同步参数占用 64 bits（崩碎态）或 72 bits（替代模型 + 进度条态）。
- **关键路径**：
  - 主开发仓库（WSL）：`/root/Opencode/OpenAvatarShield`（分支 `develop`）
  - Windows Unity 实时包目录：`F:\Desktop\OpenAvatarShield`（WSL `/mnt/f/Desktop/OpenAvatarShield`，Unity 通过 UPM *Add package from disk* 引入；**每次提交后必须同步到此目录**）
  - 参考 `lilToon 2.3.2` 与 `PCSS4lilToon` 源码位置：`D:\Unity VRchat\新风格尝试\Packages\jp.lilxyzw.liltoon\`、`D:\Unity VRchat\新风格尝试\Assets\nHaruka\PCSS4VRC\PCSS4lilToon\Shaders\`
  - 当前实测模型：`Nanodevi`（含大量 Unity 2022 `Material Variant`，例如 `Nanodevi_Hair_Purple` / `Nanodevi_Clothes_A/B_Purple`，父材质 `Nanodevi BodyFade`）

---

## 2. 架构与目录清单

### NDMF 构建管线顺序（`Editor/AvatarShieldPlugin.cs`）
1. **`BuildPhase.Resolving`**：
   - 快照 `AvatarShieldConfig.options`，识别 `IsPlayMode = Application.isPlaying && !BuildPipeline.isBuildingPlayer`。
   - 收集排除渲染器（手动排除、替代模型子树、自定义进度条）。
   - 解析蓝图 ID（`overrideBlueprintId` → `PipelineManager.blueprintId` → 去掉 `(Clone)` 的根节点名）。
   - OSC 模式：Play Mode 使用**纯内存临时密钥**（不覆写磁盘 `vault.oas.json`）；正式上传使用纯 C# RFC 2898 `Pbkdf2HmacSha256` 加密写入本地密钥库。
2. **`BuildPhase.Optimizing`**（严格排在 `AAO`、`Modular Avatar`、`TexTransTool`、`VRCFury`、`Meshia`、`NDMF Mesh Simplifier` 之后）：
   - `MeshScramblePass`（入口先调 `FallbackRobotBuilder.PrepareFallbackObject`，自动挂载 VRC 默认机器人或程序化小机器人并将其整棵子树加入排除表）→ TBN 局部切线空间 LBS 安全打乱，将 `(nonce0, amp, nonce1, 1.0)` 写入 `UV3`（Vector4）且把 `(nonce1, 1.0)` 写入 `UV4`（Vector2）供 `lilToon` 读取，并检查绑定态骨骼缩放（`CheckRestPoseBoneScales`）。
   - `MaterialPatchPass` → 调用 `OasMaterialLibrary.GetOrCreate(..., persist: false)`（构建期绝不写 `AssetDatabase`）+ `LilToonAdapter` V5 `.lilcontainer` 附带着色器；用 `CopyCommonProperties` 保留目标着色器 `_Oas*` 属性；按 `IsPlayMode && allowPlayModeLocalUnlock` 决定预览解锁或锁定写 `0`。
   - `TextureScramblePass` → 对声明 `_OasTexEncrypted` 的材质执行 0-CRT 16×16 Feistel 块置乱 + RGB 通道置换（当前仅对内置 Toon 生效，lilToon 接入见第 5 节 P0 改进）。
   - `AnimatorKeyPass` → 注入 8 个同步 Float（`OAS_K_0..7`）与 1 个 FX 层（`OAS_One = 1.0` 驱动 8 个 `Simple1D` 子 BlendTree，彻底避免单 clip Direct BlendTree 归一化 bug）；`FallbackAndProgressBar` 模式额外注入进度条与真身/替身切换。
   - `MemeNameObfuscatePass` → 可选「棍木」整活替换，严格保留 148 个规范 MMD 形态键、VRChat 基础口型/眨眼、`Body` 与全部 Humanoid 骨骼，并递归重写所有可达 `AnimationClip` / `BlendTree` 曲线路径。

### 主要文件清单
- **Runtime**：`Runtime/AvatarShieldConfig.cs`、`Runtime/ShieldOptions.cs`
- **Editor**：
  - `Editor/AvatarShieldPlugin.cs`、`Editor/ShieldBuildContext.cs`、`Editor/VaultCrypto.cs`、`Editor/XteaCipher.cs`、`Editor/KeyDerivation.cs`
  - `Editor/LilToonAdapter.cs`（V5 官方 `.lilcontainer` 附带着色器生成器与诊断工具）
  - `Editor/OasMaterialMap.cs`（独立 `ScriptableObject` 映射资产定义）、`Editor/OasMaterialLibrary.cs`（预生成 `.mat` 库与 `CopyCommonProperties`）
  - `Editor/MeshScramblePass.cs`、`Editor/MaterialPatchPass.cs`、`Editor/TextureScramblePass.cs`、`Editor/AnimatorKeyPass.cs`、`Editor/FallbackRobotBuilder.cs`、`Editor/MemeNameObfuscatePass.cs`、`Editor/MmdAndBaseWhitelist.cs`
  - `Editor/Inspector/AvatarShieldConfigEditor.cs`（全中文 Inspector + 密钥库口令显示/验证 + lilToon V5 状态与一键生成按钮）
- **Shaders**：
  - `Shaders/Include/OpenAvatarShieldOsc.hlsl`（56-bit XTEA 顶点解密）
  - `Shaders/Include/OpenAvatarShield.hlsl`（离线 LUT 顶点解密）
  - `Shaders/Include/OpenAvatarShieldTex.hlsl`（0-CRT 16×16 Feistel 贴图解密）
  - `Shaders/OpenAvatarShieldOscToon.shader`、`Shaders/OpenAvatarShieldToon.shader`、`Shaders/OpenAvatarShieldProgressBar.shader`
- **Companion（Windows OSC 助手）**：
  - `Companion/oas_osc_companion.py`、`Companion/oas_osc_ui.py`、`Companion/启动OSC助手.bat`
- **Tests~（离线自动化验证套件）**：
  - `Tests~/verify_math_roundtrip.py`
  - `Tests~/verify_osc_dual_symmetric.py`
  - `Tests~/verify_liltoon_adapter.py`
  - `Tests~/verify_v03_features.py`

---

## 3. 当前进展、最新修复与下一步立刻要做的 Unity 验证

### 关键提交脉络（`develop`）
- `adf97c9`：允许密钥库放在 `Assets/`、加固 NDMF `AssetSaver` 与 Play Mode 临时密钥保护
- `f803c6d`：纯 C# `Pbkdf2HmacSha256`、`EditorPrefs` 口令优先、Python 助手混合密钥库与旧 SHA-1 回退
- `1602be8`：修复 Mecanim 单 clip Direct BlendTree 归一化 bug（改为 `OAS_One` + 8× `Simple1D`）
- `c7a12cc`：新增 VRC 默认机器人替代模型与完整子树排除、Play Mode 材质直写预览解锁
- `0d07e5d` → `afd7c43`：升级为 lilToon 官方 `.lilcontainer` 架构 + 三阶段 `ForceUpdate` 导入 + 诊断输出
- `e6f54cb` → `317d1e5` → `180c7f4`：新增 `OasMaterialLibrary` 预生成 `.mat` 方案；定位并修复 `CopyPropertiesFromMaterial` 覆盖 `_Oas*` 属性表的问题；禁止构建期写 `AssetDatabase`
- `5a23ec3`：**定位并修复「属性已写入但网格仍破碎」的 DX11 FXC `inout` 别名覆盖 bug（升级到 lilToon V5）**，原地更新保留 `.lilcontainer` `.meta` GUID，增加 `[OpenAvatarShield] 首材质诊断` 与 `CheckRestPoseBoneScales`
- **最新提交**：将 `OasMaterialMap` 拆分为独立文件 `Editor/OasMaterialMap.cs`，修复 Unity 报错 `No script asset for OasMaterialMap`

### 待 Unity 实机验收（接手后第一步）
目前全部 4 套 Python 测试脚本均通过，但 **V5 FXC 修复**与 **`OasMaterialMap.cs` 拆分**尚未在 Unity 里跑最后一次实机验证。请按顺序操作：
1. **退出 Play Mode**，如 `Assets/OpenAvatarShield_Generated/Materials/` 下有之前报错残留的旧 `OAS_MaterialMap_*.asset`，先删掉它。
2. 选中模型上的 `AvatarShieldConfig`，点击 **「生成 / 刷新 lilToon 附带着色器」**，确认 Console 打印 `编译错误=0, 缺属性=0` 且 Inspector 显示 **`V5 已就绪`**。
3. 点击 **「为此模型生成加密材质」**（确认不再报 `No script asset for OasMaterialMap`，且 `*_OAS.mat` 上能看到 `OAS Public Salt Lo`）。
4. 勾选 **「允许 Play Mode 本地预览解锁」**，进入 **Play Mode**：
   - 若模型恢复 100% 平滑 → lilToon V5 基础管线验收通过，可直接进入第 5 节的 P0 改进。
   - 若仍有局部刺或整身破碎 → 复制 Console 中 **`[OpenAvatarShield] 首材质诊断`** 那一行及所有 `[OpenAvatarShield]` 警告（特别是 `绑定姿态骨骼缩放` 警告），按下面顺序排查：
     1. 检查 `playModeDirectUnlock` 是否为 `True`、`Keys` 是否与 `expected` 一致、`AmpScale` 是否为 `1`。
     2. 检查是否触发 `绑定姿态骨骼缩放` 警告（若有，推进 P1 骨骼缩放补偿）。
     3. 检查场景里是否同时运行了 `Gesture Manager` 或其它 Animator 把 `OAS_K_0..7` 覆写回了 `0`。

---

## 4. 已踩过的坑与硬性开发约束

1. **DX11 FXC `inout` 参数别名覆盖（最隐蔽的坑）**：
   - `lilToon` 的 `lil_common_vert.hlsl` 以 `lilCustomVertexOS(input, uvMain, input.positionOS)` 调用，`inout appdata input` 与 `inout float4 positionOS` 指向同一字段。
   - 在 DX11 FXC（copy-in / copy-out）下，只写 `positionOS.xyz` 会被 `inout appdata input` 的 copy-out 覆盖回破碎顶点。必须同时写 `positionOS.xyz = _oasPos;` 和 `OAS_SYNC_INPUT_POS(_oasPos);`（`input.positionOS.xyz = _oasPos;`）。
2. **`Material.CopyPropertiesFromMaterial` 会抹掉 `_Oas*` 属性**：
   - 目标材质是新 Shader、源材质是原版 lilToon（尤其是 Material Variant）时，禁止调用 `CopyPropertiesFromMaterial(src)`，必须使用 `OasMaterialLibrary.CopyCommonProperties(dst, src)` 按同名同类型逐项拷贝。
3. **NDMF / `ApplyOnPlay` 期间禁止写 `AssetDatabase`**：
   - 构建期调用 `AssetDatabase.CreateAsset` 会触发资产重载，使旧的 `ScriptableObject` 引用变成 fake-null。构建路径统一传 `persist: false` 走纯内存模板 + `context.AssetSaver.SaveAsset`。
4. **Unity `ScriptableObject` 同名文件铁律**：
   - 任何可序列化 `ScriptableObject`（如 `OasMaterialMap`）必须放在与其类名完全同名的 `.cs` 文件内。
5. **`.lilcontainer` 顺序导入与 `.meta` GUID 保留**：
   - `lts*.lilcontainer` 字母序早于 `ltspass_*.lilcontainer`，必须分 3 阶段写盘并带 `ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport` 强制重导。
   - 升级 V4→V5 时**只删旧版 `OAS_lilToon_*` 文件，原地覆盖 `.lilcontainer`**，避免破坏已有 `*_OAS.mat` 的 Shader GUID。
6. **Mono PBKDF2 与 Mecanim Direct BlendTree**：
   - Unity/Mono 下 `Rfc2898DeriveBytes(..., SHA256)` 存在兼容问题，必须保留 `VaultCrypto.cs` 的纯 C# `Pbkdf2HmacSha256`。
   - Mecanim 单 clip Direct BlendTree 会把任意非零权重归一化到 127，必须保持 `OAS_One = 1.0` + 8× `Simple1D` 子树结构。
7. **硬性工程约束**：
   - **无 lilToon 零编译错误**：禁止在任何 C# 文件中直接引用 `lilToon.Editor` 程序集类型，也不直接引用 `UnityEditor.Rendering.ShaderCompilerMessageSeverity`（跨 Unity 版本兼容）。
   - **静态测试校验**：每次改动后必须跑通全部 4 套 `Tests~/verify_*.py`；注意括号平衡检查器会扫描全部 `.cs` / `.hlsl` / `.shader` 文件，避免在 `.cs` 中出现 `'"'` 字符字面量或未配对花括号。

---

## 5. 准备的改进（下一步开发路线图）

### P0：lilToon NDMF 构建期材质与着色器内容打乱（防拖回原版 lilToon 直接还原）
> 目标：即使他人解包后直接把材质 Shader 切回原版 `lilToon`，看到的依然是错乱贴图、错位 UV 和异常色彩，彻底堵死“拉回原着色器白嫖”的路径。全部基于同一 56-bit OSC 密钥，**0 CRT、0 额外同步比特**。

1. **0-CRT 16×16 Feistel `_MainTex` 贴图置乱接入 lilToon**：
   - 在 `LilToonAdapter.cs` 生成的 `custom_insert.hlsl` 中引入 `OpenAvatarShieldTex.hlsl`（定义 `OAS_SKIP_UNIFORM_DECLARATIONS`），在 `lilCustomShaderProperties.lilblock` 与 `LIL_CUSTOM_PROPERTIES` 中增加 `_OasTexEncrypted`。
   - 利用 `lilToon 2.3.2` 官方片段钩子 `OVERRIDE_MAIN`（位于 `lil_pass_forward_normal.hlsl`）与 `LIL_CUSTOM_VERTEX_OS` 配合，在 `_OasTexEncrypted > 0.5` 时按 `OasOscDecryptMainTex` 实时采样还原 16×16 Feistel 分块与 RGB 通道置换。
   - 在 `TextureScramblePass.cs` 放开对 lilToon 附带着色器材质的加密支持（与现有 `encryptMainTextures` 开关联动）。
2. **UV0 顶点域可逆加密**：
   - 在 `MeshScramblePass.cs` 构建期对受保护网格的 `UV0` 按顶点/nonce 与 56-bit 密钥做可逆偏移/仿射置乱（保留在安全范围避免精度损失）。
   - 在 `custom.hlsl` 的 `LIL_CUSTOM_VERTEX_OS` 内同步还原 `input.uv0` 与 `uvMain`（因为 `lil_common_vert.hlsl` 第 98 行在调用 `lilCustomVertexOS` 之前已用原始 `input.uv0` 算过一次 `uvMain`，所以需同时更新 `input.uv0` 与 `uvMain = lilCalcUV(input.uv0, _MainTex_ST)`）。
3. **静态非动画材质数值混淆**：
   - 构建期扫描所有可达 `AnimationClip` 收集被动画驱动的材质属性白名单（避免破坏换色/发光/开关动画）。
   - 对未被动画驱动的静态数值（如 `_Color`、`_OutlineColor`、`_EmissionColor`、`_MainTex_ST`）按 56-bit 密钥写入可逆混淆值，在 lilToon 自定义着色器宏（`OVERRIDE_MAIN`、`BEFORE_OUTLINE_COLOR` 等）内实时还原；拖回原版 lilToon 会直接偏色/错位。
4. **（可选进阶）附带着色器自定义属性名随机化**：
   - 生成时为 `_OasKey0..7`、`_OasSaltLo/Hi` 等生成每工程/每构建随机后缀，并由 `MaterialPatchPass` 与 `AnimatorKeyPass` 动态读取同一映射表，降低基于固定属性名的批量静态匹配效率。

### P1：非 1.0 绑定骨骼缩放（Scaled Bones）自适应补偿
- 若实机验收中 `MeshScramblePass.CheckRestPoseBoneScales` 检出某些 Booth 模型（或改体型/改头身比模型）存在非 1.0 绑定姿态骨骼缩放：
  - 对刚性顶点（单骨骼权重 ≥ 0.9995），计算 `m = smr.worldToLocal * bone.localToWorld * bindpose` 的列模长 `(sx, sy, sz)`，将构建期 TBN 偏移按对应骨骼缩放做预补偿（或仅对近似等比缩放骨骼除以 `s`），保证着色器侧单位化 `N, T, B` 减回去后误差重新回到 `< 1e-6m`。

### P2：Windows OSC 助手体验与独立分发完善
- **房间白名单 / `isFriend` 实机联调**：实测 `VrcLogRoomWatcher` 对 VRChat 最新日志格式的进房/退房解析、好友自动放行与非好友入房立即撤钥停发。
- **一键打包独立 `.exe`**：新增 PyInstaller 打包脚本，产出免安装 Python 的单文件 Windows GUI 程序（`OpenAvatarShield_OSC.exe`）。
- **VRChat OSC 缓存提示/自动清理**：检测 `%AppData%\..\LocalLow\VRChat\VRChat\OSC\<usr>\Avatars\<avtr>.json` 中是否缺少 `OAS_K_0..7` 定义，提供一键清理/重置引导。

### P3：扩展 lilToon 变体覆盖
- 在 `LilToonAdapter.SupportedVariants` 中按需补充 `lilToonLite`、`lilToonMulti`、`lilToonFur`、`lilToonRefraction`、`lilToonGem` 及其 Outline 变体（沿用同一套 `.lilcontainer` 架构）。

### P4：VRChat 实机上传端到端验收清单
- [ ] Play Mode 下 Nanodevi（含 Material Variant）V5 解密 100% 平滑，0 报错、0 缺属性。
- [ ] 正式上传 `.vrca` 后确认密钥仅写入本地 `vault.oas.json`，包内材质 `_OasKey0..7 == 0`。
- [ ] 未开 OSC 助手进入 VRChat：崩碎态显示刺猬；替代模型态显示 VRC 默认机器人 + 0% 进度条（机器人本体不被打乱/重命名）。
- [ ] 启动 Windows OSC 助手输入口令，进入世界后自动识别 `/avatar/change`、推送 56-bit 密钥并将进度条平滑推满 100%，模型瞬间还原。
- [ ] 开启「棍木」整活模式，进入 MMD 舞蹈世界确认口型/眨眼/表情与 `Body` 完好无损。
