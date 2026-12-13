# OpenAvatarShield 系统架构与技术白皮书 (`v1.0.0`)

本文档面向开发者与进阶用户，详细说明 OpenAvatarShield 的零 CRT 密码学设计、`avtr_` 蓝图加盐机制、骨骼缩放补偿数学、0-CRT 贴图/UV0/材质防回退方案、棍木全量混淆白名单体系及安全边界。

---

## 1. 架构对比

| 维度 | 传统重型 CRT 方案 | **OpenAvatarShield v1.0.0 (`OSC XTEA`)** |
| --- | --- | --- |
| **密钥存放位置** | 离线内嵌于 `.vrca` | **仅存佩戴者本地认证加密密钥库（绝不入包）** |
| **离线防盗强度** | 客户端白盒混淆 | **$2^{56}$ 密码学隔离 + `avtr_` HMAC 加盐（无密钥离线不可解）** |
| **运行时蓝图校验** | 不支持 | **支持（OSC `9001` `/avatar/change` 实时校验并参与 HMAC 派生）** |
| **CRT / LUT 显存** | ~42 MB（12 张轮询 CRT） | **0 KB（0 CRT，0 LUT 贴图）** |
| **同步参数预算** | 48 / 256 bits | **64 / 256 bits（Fallback + 进度条 65 bits；`feat/async-20bit-sync` 分支支持 20 / 256 bits）** |
| **FX / Action 状态机** | 319 Action + 289 Driver | **1 FX 层 / 1 状态 / 0 转移 / 0 Driver** |
| **渲染器侵入性** | 掏空 Body + 6 粒子假身 | **保留原生 `SkinnedMeshRenderer` 与 BlendShape** |

---

## 2. 密钥本地隔离 + `avtr_` 蓝图加盐数据流

```mermaid
flowchart LR
    subgraph PC["佩戴者本地电脑 (绝不进入 .vrca)"]
        V["vault.oas.json\nPBKDF2-HMAC-SHA256 (200k)\n+ HMAC-SHA256-CTR + Encrypt-then-MAC\n保存 raw_limbs + avtr_salted"] --> APP["OSC 解锁助手\n监听 UDP 9001 /avatar/change"]
        APP -->|"effective_limbs = HMAC-SHA256(raw_limbs,\n'OAS_AVTR_SALT_V1|' + live_avtr_id)"| SEND["发送 8x 7-bit Quantized Floats\n/avatar/parameters/OAS_K_0..7"]
    end

    VRC9001["VRChat OSC (UDP 9001)\n实时广播当前 blueprintId (avtr_...)"] --> APP
    SEND --> VRC9000["VRChat OSC (UDP 9000)"]

    subgraph AVATAR[".vrca 模型端 (不含任何密钥)"]
        VRC9000 --> FX["FX 极简透传层\n1 层 / 1 状态 (WD ON) / m_NormalizedBlendValues=false\nDirect BlendTree (8x Simple1D) -> _OasKey0..7"]
        FX --> VS["OpenAvatarShieldOsc.hlsl + Tex.hlsl (SM 4.0)\n16 轮 XTEA-64/128 顶点/UV0/材质还原\n+ 16x16 Feistel 0-CRT 贴图还原"]
    end
```

### 2.1 `avtr_` 蓝图 ID 三重加盐与两步空壳预注册
为防止密钥复用（例如多个模型使用相同基础密钥或条目被复制到其他蓝图）导致连带泄露，启用 `bindBlueprintSalt = true` 后，官方 `avtr_` 蓝图 ID 会进入三处密码学派生：
1. **运行时密钥派生（KDF）**：
   - 构建期生成随机 56-bit `rawLimbs`（8 × 7-bit），仅将 `rawLimbs` 写入本地 `vault.oas.json`（标记 `avtr_salted: true`）。
   - 实际用于加密网格/贴图/UV0/材质参数与 GPU 解密的 56-bit 有效密钥由 `HMAC-SHA256(key=rawLimbs[0..7], msg="OAS_AVTR_SALT_V1|" + blueprintId)` 截取前 8 字节低 7 位得到（单向不可逆）。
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
  - 在蒙皮后空间构造正交切线基 $(N_i, T_i, B_i)$，并通过 $A_i^{-1}$ 反向预补偿写入网格顶点，保证任意等比缩放（`0.01x` ~ `100x`）还原误差 $< 10^{-6}\text{ m}$；对非等比缩放骨骼按 $\|N_{\text{dir}} - N_{\text{invT}}\|$ 施加各向异性误差上限。
- **多材质子网格与退化切线守卫**：对同一渲染器内混用未适配着色器的子网格，自动跳过未适配槽位顶点（标记 `oasMeta.w = 0`）；同时拒绝退化法线（`nLenSq < 1e-4`）、退化/共线切线（`tLenSq < 1e-4`）及无效切线手性（`|tangent.w| < 0.5`）的细微面部/嘴部/睫毛/眼高光顶点，并收紧 BlendShape 法线/切线增量检测阈值至 `1e-10`，防止描边与细小网格出现局部炸刺。

---

## 3.1 1-bit Bool 内置进度条与替代模型骨骼合并（`FallbackPreparePass`）

- **1-bit Bool 触发内置进度条动画**：在 `FallbackAndProgressBar` 模式下，使用单个 1-bit 同步 Bool（`<prefix>Unlock`）取代旧版 8-bit Float，Sync64 总同步预算由 72 bits 降至 **65 / 256 bits**（省 7 bits）。`OAS_FallbackPresentation` 状态机采用 3 状态（`Locked -> Unlocking -> Unlocked`）：收到 `Unlock = true` 后播放内置非循环动画 `OAS_Fallback_UnlockAnim`（时长 `progressBarDuration` 可配，平滑驱动 `material._OasProgress` 从 `0 -> 1`），播完通过 `hasExitTime = true, exitTime = 1.0` 自动切入 `Unlocked` 隐藏替代模型与进度条；若途中 `Unlock = false` 则零延迟切回 `Locked`。
- **Modular Avatar Merge Armature 自动骨骼合并**：`FallbackPreparePass` 在 `BuildPhase.Transforming` 且 `.BeforePlugin("nadena.dev.modular-avatar")` 运行。对于含 `SkinnedMeshRenderer` 的完整人形替代模型（如 VRC 默认机器人或自定义人形 Prefab）：
  1. 先于清理 `Animator` 前提取 Humanoid 骨骼映射，并通过 `AlignFallbackHierarchyToHost` 自动对齐骨骼名称及缺失的中间骨骼（如 `UpperChest`）；
  2. 检测到 Modular Avatar 时通过反射挂载 `ModularAvatarMergeArmature` 合并到宿主 Armature/Hips（零硬编译依赖）；未安装 MA 时自动回退到内置 `MergeFallbackArmatureNative` 重绑 `bones`/`bindposes`；
  3. 在合并前将全部替代模型 `Renderer` 注册到 `ExcludedRenderers` 与 `FallbackRenderers`，保证即便 MA 将挂在骨骼上的渲染器移入宿主 Armature，也绝不会被误打乱且在解锁时全部正确隐藏。

---

## 4. 0-CRT 贴图加密、UV0 加密与静态材质参数防回退

1. **0-CRT 16×16 Feistel 贴图加密（`TextureScramblePass` + `OpenAvatarShieldTex.hlsl`）**：
   - 使用 4 轮 8-bit 平衡 Feistel 双射洗牌 `16×16` 图块 + 每块 6 向 RGB 通道置乱 + GPU `LIL_SAMPLE_2D_GRAD` / `tex2Dgrad` 半像素钳位采样（零 CRT、零接缝）。
   - **槽位隔离（`isolateMainTexSlot`）**：对不透明材质，将加密主贴图放入 `_OasMainTex`，原版 `_MainTex` 槽位仅放 16×16 占位噪点图；对 Cutout/Transparent 等含 Alpha 镂空的材质，自动为 `_MainTex` 生成「随机噪点 RGB + 真实 Alpha」防回退占位图，既不泄露任何 RGB 贴图内容，又保证 lilToon 的 Outline / ShadowCaster Pass 裁剪轮廓完全正确。64 倍数尺寸贴图自动使用 `DXT5` 压缩（4×4 压缩块与 16×16 Feistel 块边界严格对齐，避免 4 倍显存膨胀）。
2. **UV0 顶点域可逆加密（`encryptMeshUv0`）**：
   - 使用 16 轮 XTEA（域分离常量 `0x55AA33` / `0xAA55CC`）为每个受保护顶点生成 `[-0.5, +0.5]` 偏移，CPU 端加到 `uv0`，GPU 端在顶点着色器减去并同步更新 `uvMain -= delta * _MainTex_ST.xy`。倒回原版着色器后 UV 彻底碎裂。
3. **静态材质参数可逆混淆（`obfuscateMaterialParams`）**：
   - `AnimatedPropertyScanner` 自动扫描所有 Playable Layer `AnimationClip`（含 float 曲线与 `ObjectReferenceCurve`），跳过任何被动画驱动的属性。
   - 对未动画化的 `_MainTex_ST` 做可逆仿射变换，对未动画化的 `_Color` 在 Linear/Gamma 色彩空间中执行通道翻转 + 6 向 RGB 置乱（纯白 `(1,1,1)` 必然变色；HDR 颜色自动降级为纯置乱），以位掩码写入 `_OasMatObfuscated`。

---

## 5. 棍木全量混淆架构（`MemeNameObfuscatePass`）

- 在全部 OAS 保护 Pass 之后最后运行，自动深拷贝非临时 Playable Layer 控制器（绝不修改原工程资产）。
- 混淆范围：非白名单 BlendShape、非骨骼 GameObject、所有 Playable Layer 的 Layer / StateMachine / State / BlendTree 名称、局部非同步 Animator 参数、以及临时克隆的 Mesh / Material / Texture / AnimationClip / AnimatorController / ExpressionParameters 资产名。
- 严格白名单保护：148 个标准 MMD BlendShape、VRChat Viseme/眨眼、名为 `Body` 的对象、Humanoid 骨骼、`SkinnedMeshRenderer.bones`/`rootBone`、`VRCPhysBone.rootTransform`、`AvatarMask` 路径、VRChat 内置参数、`VRCExpressionParameters`、`VRCExpressionsMenu`、PhysBone/Contact 参数、`OAS_*` 参数与 `proxy_*` 占位动画；并同步重写所有动画的 float 曲线（含 AAP）、`ObjectReferenceCurve`、过渡条件、混合树参数与 `VRCAvatarParameterDriver`。

---

## 6. 自动化验证测试

```bash
python3 Tests~/verify_osc_dual_symmetric.py   # 密钥库 + avtr_ 加盐 + UDP OSC + XTEA/LBS/骨骼缩放补偿 + 静态校验
python3 Tests~/verify_liltoon_adapter.py      # lilToon v1.2 无损附带宏 + 描边修复 + UV3/UV4 校验
python3 Tests~/verify_features.py             # Feistel 贴图 + UV0/材质防回退 + 棍木混淆 + isFriend + UI/EXE 工具链校验
```

---

## 7. 坦诚的安全边界声明

- **离线 `.vrca` 窃取**：56-bit 密钥从未进入 `.vrca` 文件，且经 `avtr_` HMAC 加盐绑定，离线获取 `.vrca` 无法静态还原网格、贴图、UV0 与被混淆材质参数。
- **在线同房边界**：佩戴者开启 OSC 解锁并身处 VRChat 房间时，VRChat 网络层必须将同步参数分发给同房客户端以完成正常渲染；建议在陌生公共房点击「一键上锁」或启用「仅好友可见」守卫，并可随时重新上传自动轮换密钥。
