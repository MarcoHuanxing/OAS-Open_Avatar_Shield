# OpenAvatarShield 系统架构与技术白皮书 (`v1.0.1`)

本文档面向开发者与进阶用户，详细说明 OpenAvatarShield 的零 CRT 密码学设计、`avtr_` 蓝图加盐机制、骨骼缩放补偿数学、0-CRT 贴图与材质防回退方案、棍木全量混淆白名单体系及安全边界。

---

## 1. 核心特性与技术指标

| 维度 | **OpenAvatarShield v1.0.1 (`OSC XTEA`)** |
| --- | --- |
| **密钥存放位置** | **按模型独立保存 `<蓝图ID>.oas.json`（绝不入 `.vrca`）** |
| **离线防盗强度** | **$2^{56}$ 密码学隔离 + `avtr_` HMAC 加盐（无密钥离线不可解）** |
| **运行时蓝图校验** | **支持（OSC `9001` `/avatar/change` + VRChat 日志/缓存自动识别）** |
| **CRT / LUT 显存** | **0 KB（0 CRT，0 LUT 贴图）** |
| **同步参数预算** | **20 / 256 bits（异步 TDM 默认）或 64 / 256 bits（同步直传）** |
| **FX 状态机结构** | **Sync64：1 层 1 状态直传；Async20：2 层 AAP 锁存（0 CRT）** |
| **渲染器侵入性** | **保留原生 `SkinnedMeshRenderer` 与 BlendShape** |

---

## 2. 密钥本地隔离 + `avtr_` 蓝图加盐数据流

```mermaid
flowchart LR
    subgraph PC["佩戴者本地电脑 (绝不进入 .vrca)"]
        V["<blueprintId>.oas.json\nPBKDF2-HMAC-SHA256 (200k)\n+ HMAC-SHA256-CTR + Encrypt-then-MAC\n保存 raw_limbs + sync_mode + avtr_salted"] --> APP["OSC 解锁助手\n自动识别 avtr_ · 动态切换 20-bit/64-bit"]
        APP -->|"effective_limbs = HMAC-SHA256(raw_limbs,\n'OAS_AVTR_SALT_V1|' + live_avtr_id)"| SEND["OSC 发送（20-bit TDM 轮播 / 64-bit 直传）"]
    end

    VRC9001["VRChat OSC (UDP 9001) + output_log\n实时广播/识别当前 blueprintId (avtr_...)"] --> APP
    SEND --> VRC9000["VRChat OSC (UDP 9000)"]

    subgraph AVATAR[".vrca 模型端 (不含任何密钥)"]
        VRC9000 --> FX["FX 驱动层\nAsync20 AAP 锁存 / Sync64 直传 -> _OasKey0..7"]
        FX --> VS["OpenAvatarShieldOsc.hlsl + Tex.hlsl (SM 4.0)\n16 轮 XTEA-64/128 顶点与材质还原\n+ 16x16 Feistel 0-CRT 贴图还原"]
    end
```

### 2.1 `avtr_` 蓝图 ID 三重加盐与两步空壳预注册
为防止密钥复用（例如多个模型使用相同基础密钥或条目被复制到其他蓝图）导致连带泄露，启用 `bindBlueprintSalt = true` 后，官方 `avtr_` 蓝图 ID 会进入三处密码学派生：
1. **运行时密钥派生（KDF）**：
   - 构建期生成随机 56-bit `rawLimbs`（8 × 7-bit），仅将 `rawLimbs` 写入按模型独立的 `<蓝图ID>.oas.json`（标记 `avtr_salted: true` 与 `sync_mode`）。
   - 实际用于加密网格/贴图/材质参数与 GPU 解密的 56-bit 有效密钥由 `HMAC-SHA256(key=rawLimbs[0..7], msg="OAS_AVTR_SALT_V1|" + blueprintId)` 截取前 8 字节低 7 位得到（单向不可逆）。
   - 运行时 OSC 助手收到 VRChat 广播的实时 `/avatar/change` `avtr_...` 后，现场用该实时 ID 计算 `effective_limbs` 再下发。若有人将模型重传至新 `avtr_` ID 或套用他人的密钥库条目，派生结果完全雪崩失效。
2. **48-bit 公共盐混合**：`SHA-256("OAS_BP_PUB_SALT_V1|" + blueprintId)` 前 6 字节按位异或混入 `_OasSaltLo` / `_OasSaltHi`（各 24-bit，IEEE-754 float32 严格无损整数）。
3. **逐网格 Nonce 盐绑定**：`meshSalt = Fnv1a32(blueprintId + "|" + rendererName + "|" + meshName)`。

**新模型空壳预注册流程（`autoEmptyShellPreUpload = true`）**：
- 正式上传时若 `PipelineManager.blueprintId` 尚未分配官方 `avtr_` ID，`AvatarShieldPlugin` 会在 NDMF 构建克隆体上触发 `EmptyShellPreUploadPass`：移除全部真实网格、材质、贴图、Dynamics 与控制器，仅保留合规 Humanoid 骨架与一个 12 三角形的立方体占位体上传，确保未加盐的真实资产绝不离开本机。
- `BlueprintPreRegisterHelper` 通过反射监听 `VRCSdkControlPanel` / `IVRCSdkAvatarBuilderApi.OnSdkUploadSuccess`，在 VRChat 下发 `avtr_` ID 并回填至 `PipelineManager.blueprintId` 后弹窗提示执行第二次 `Build & Publish`，自动完成正式 `avtr_` 加盐加密上传。

---

## 3. TBN 顶点加密、LBS 误差限幅与绑定姿态骨骼缩放补偿

- **IEEE-754 float32 24-bit 精确解包**：HLSL 侧使用 `(uint)round(clamp(x, 0.0, 16777215.0))` 替代 `floor(x + 0.5)`，避免在 `[2^23, 2^24 - 1]` 区间因 IEEE-754 `float32 + 0.5` 向偶数舍入导致 43.75% 的奇数盐/Nonce 损坏。
- **LBS 多骨骼关节 90° 弯曲误差解析限幅**：对权重最大值 $w_{\max} < 0.9995$ 的过渡关节顶点，自动施加振幅上限 $\text{amp} \le \frac{\epsilon_{\max}}{5 (1 - w_{\max})}$（默认 $\epsilon_{\max} = 1\text{ mm}$），并跳过含 BlendShape 法线/切线增量的顶点，保证大幅动作绝不裂面。
- **绑定姿态骨骼缩放自适应补偿**：构建期对每根骨骼计算线性矩阵 $M_b = (\text{bone.localToWorldMatrix} \cdot \text{bindpose}_b)_{3\times 3}$，对每个顶点加权合成 $A_i = \sum_k w_{ik} M_{b_k}$：
  - 若 $\det(A_i) \le 10^{-6}$（零缩放或负缩放镜像骨骼），安全跳过该顶点。
  - 构造与 Unity 蒙皮输出尺度协变的切线基底 $(\mathbf{n}_0, \mathbf{t}_0, A_i^{-1} \mathbf{v}_B)$（$\|\mathbf{v}_B\| = \sqrt{\ell_N \ell_T}$），保证任意等比缩放（`0.01x` ~ `100x`）还原误差 $< 10^{-6}\text{ m}$；对非等比缩放骨骼按 $\|N_{\text{dir}} - N_{\text{invT}}\|$ 施加各向异性误差上限。
- **尺度协变蒙皮基底（第一人称 HeadChop 与动态骨骼缩放免疫）**：Unity 内置 `SkinnedMeshRenderer` 蒙皮直接用混合骨骼矩阵 $S_i$ 变换位置、法线与切线且不重归一化。`OasOscDecryptVertexWithParams` 直接利用未归一化的 `normalOS`、`tangentOS.xyz` 及按 $\sqrt{\ell_N \ell_T}$ 缩放的 `vB` 进行还原，使 VRChat 第一人称 HeadChop（`Head` 骨骼缩放到 `0.0001`/`0` 及 `Head+Neck` 权重过渡区）、游戏内 Avatar Scaling 与 Animator 骨骼缩放开关下的加密偏移严格精确抵消为零。
- **多材质子网格守卫**：对同一渲染器内混用未适配着色器的子网格，自动跳过未适配槽位顶点（标记 `oasMeta.w = 0`），保证不会出现未解密子网格。

---

## 3.1 内置进度条与替代模型骨骼合并（`FallbackPreparePass`）

- **内置进度条动画**：在 `FallbackAndProgressBar` 模式下，`OAS_FallbackPresentation` 状态机在解锁时驱动内置进度条 `material._OasProgress` 从 `0 -> 1` 平滑推满后自动切入 `Unlocked` 隐藏替代模型与进度条；锁定则零延迟切回 `Locked`。
- **Modular Avatar Merge Armature 自动骨骼合并**：`FallbackPreparePass` 在 `BuildPhase.Transforming` 且 `.BeforePlugin("nadena.dev.modular-avatar")` 运行。对于含 `SkinnedMeshRenderer` 的完整人形替代模型（如 VRC 默认机器人或自定义人形 Prefab）：
  1. 先于清理 `Animator` 前提取 Humanoid 骨骼映射，并通过 `AlignFallbackHierarchyToHost` 自动对齐骨骼名称及缺失的中间骨骼（如 `UpperChest`）；
  2. 检测到 Modular Avatar 时通过反射挂载 `ModularAvatarMergeArmature` 合并到宿主 Armature/Hips（零硬编译依赖）；未安装 MA 时自动回退到内置 `MergeFallbackArmatureNative` 重绑 `bones`/`bindposes`；
  3. 在合并前将全部替代模型 `Renderer` 注册到 `ExcludedRenderers` 与 `FallbackRenderers`，保证即便 MA 将挂在骨骼上的渲染器移入宿主 Armature，也绝不会被误打乱且在解锁时全部正确隐藏。

---

## 4. 0-CRT 贴图加密与静态材质参数防回退

1. **0-CRT 16×16 Feistel 贴图加密（`TextureScramblePass` + `OpenAvatarShieldTex.hlsl`）**：
   - 使用 4 轮 8-bit 平衡 Feistel 双射洗牌 `16×16` 图块 + 每块 6 向 RGB 通道置乱 + GPU `LIL_SAMPLE_2D_GRAD` / `tex2Dgrad` 半像素钳位采样（零 CRT、零接缝）。
   - **槽位隔离与防泄漏清理（`isolateMainTexSlot`）**：将加密主贴图放入 `_OasMainTex`，原版 `_MainTex` 槽位仅放 16×16 占位噪点图；同时在 `MaterialPatchPass` 与 `TextureScramblePass` 中彻底清理 `lilToon` 隐藏的 SRP 兼容别名（`_BaseMap`、`_BaseColorMap`、`_BaseColor`）、旧着色器遗留的孤儿 `m_SavedProperties.m_TexEnvs` 条目以及未启用功能槽位里指向原主贴图的引用，并对仍处于启用状态且直接复用原主贴图的槽位输出构建警告，防止未加密原图被 Unity 打包进 `.vrca`。64 倍数尺寸贴图自动使用 `DXT5` 压缩（4×4 压缩块与 16×16 Feistel 块边界严格对齐，避免 4 倍显存膨胀）。
2. **静态材质参数可逆混淆（`obfuscateMaterialParams`）**：
   - `AnimatedPropertyScanner` 自动扫描所有 Playable Layer `AnimationClip`（含 float 曲线与 `ObjectReferenceCurve`），跳过任何被动画驱动的属性。
   - 对未动画化的 `_MainTex_ST` 做可逆仿射变换，对未动画化的 `_Color` 在 Linear/Gamma 色彩空间中执行通道翻转 + 6 向 RGB 置乱（纯白 `(1,1,1)` 必然变色；HDR 颜色自动降级为纯置乱），以位掩码写入 `_OasMatObfuscated`。

---

## 5. 棍木全量混淆架构（`MemeNameObfuscatePass`）

- 在全部 OAS 保护 Pass 之后最后运行，自动深拷贝非临时 Playable Layer 控制器（绝不修改原工程资产）。
- 混淆范围：非白名单 BlendShape、非骨骼 GameObject、所有 Playable Layer 的 Layer / StateMachine / State / BlendTree 名称、局部非同步 Animator 参数、以及临时克隆的 Mesh / Material / Texture / AnimationClip / AnimatorController / ExpressionParameters 资产名。
- 严格白名单保护：148 个标准 MMD BlendShape、VRChat Viseme/眨眼、名为 `Body` 的对象、Humanoid 骨骼、`SkinnedMeshRenderer.bones`/`rootBone`、`VRCPhysBone.rootTransform`、`AvatarMask` 路径、VRChat 内置参数、`VRCExpressionParameters`、`VRCExpressionsMenu`、PhysBone/Contact 参数、`OAS_*` 参数与 `proxy_*` 占位动画；并同步重写所有动画的 float 曲线（含 AAP）、`ObjectReferenceCurve`、过渡条件、混合树参数与 `VRCAvatarParameterDriver`。

---

## 6. 坦诚的安全边界声明

- **离线 `.vrca` 窃取**：56-bit 密钥从未进入 `.vrca` 文件，且经 `avtr_` HMAC 加盐绑定，离线获取 `.vrca` 无法静态还原网格、贴图与被混淆材质参数。
- **在线同房边界**：佩戴者开启 OSC 解锁并身处 VRChat 房间时，VRChat 网络层必须将同步参数分发给同房客户端以完成正常渲染；建议在陌生公共房点击「一键上锁」或启用「仅好友可见」守卫，并可随时重新上传自动轮换密钥。
