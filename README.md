# OpenAvatarShield

**零 CRT、非破坏式、MIT 开源的 VRChat NDMF 轻量级着色器网格混淆插件。**

OpenAvatarShield 在不破坏原工程、不替换原生 `SkinnedMeshRenderer`、不添加任何 `CustomRenderTexture`、仅占用 **1 个 8-bit 同步 `Int`（8 / 256 bits）** 的前提下，在 NDMF 构建期根据模型蓝图 ID 派生混乱映射表并对网格执行 **TBN 局部切线空间顶点打乱**，运行时在顶点着色器中以 6 行 HLSL 实时还原。

---

## 为什么做这个项目？（开销对比）

| 维度 | 传统重型 CRT 保护方案 | OpenAvatarShield（MIT 开源） |
| --- | --- | --- |
| **CRT 数量与轮询开销** | 多张周期轮询 CRT（~40+ MB 显存） | **0 张 CRT**（仅 1 张 `256×1` RGBAFloat LUT，**4 KB** 显存，0 轮询） |
| **渲染器与 BlendShape** | 掏空原 Mesh + 粒子代理渲染器 | **完整保留原生 `SkinnedMeshRenderer`、骨骼蒙皮与 BlendShape** |
| **同步参数配额** | 48 / 256 bits（6 个隐藏 Int） | **8 / 256 bits**（仅 1 个 8-bit 同步 `Int`） |
| **Animator 复杂度** | 数百状态 + 数百 ParameterDriver | **FX 仅 1 层**（2 状态 `Locked`/`Unlocked` + 1 个 8-bit Direct BlendTree） |
| **工程侵入性与微调成本** | 需替身代配，修改模型需重走复杂流程 | **纯 NDMF 非破坏式构建**，原工程零改动，支持与 MA / AAO / TTT 协同 |
| **着色器接入** | 按着色器单独收费适配 | **一行 `#include` + 一行宏调用**，内置开源 Toon Shader 与 `lilToon` 接入模板 |

---

## 工作原理与数据流

```mermaid
flowchart LR
    BP["PipelineManager.blueprintId\n+ Custom Salt"] --> KD["KeyDerivation (NDMF Resolving)\nSHA-256 + SplitMix64\n派生 8-bit Key (1..255) + 256 项混乱映射表"]
    KD --> MS["MeshScramblePass\nTBN 局部空间双抽头顶点打乱\n(s1, amp, s2, 1.0) 写入 UV3\n关节权重衰减防裂 + 避开法线变形 BlendShape"]
    KD --> MP["MaterialPatchPass\n克隆材质并绑定 4 KB _OasPermLUT\n默认 _OasKey = 0 (锁定态)"]
    KD --> AK["AnimatorKeyPass\n注入 1 个 8-bit 同步 Int (8/256 bits)\n+ FX 1 层 (Locked / Unlocked 8-bit Direct BlendTree)"]
    MS --> SH["OpenAvatarShield.hlsl\nForwardBase / ForwardAdd / ShadowCaster\n按 _OasKey 查双抽头 LUT 实时还原 TBN 位移"]
    MP --> SH
    AK --> SH
```

### 核心数学要点

1. **为什么用 TBN 局部空间而不是世界/模型固定偏移？**
   - Unity 的执行顺序是 `原始顶点 → BlendShape → 骨骼蒙皮（LBS）→ 顶点着色器`。
   - 蒙皮旋转矩阵 $R_{\text{skin}}$ 会同时作用于顶点位移、法线 $N$ 和切线 $T$。将每个顶点沿自身 Gram-Schmidt 正交化的 $(N, T, B)$ 局部基向量打乱后，顶点着色器利用蒙皮后的 $(N', T', B')$ 减去相同分量即可精确还原（刚性单骨骼顶点误差 `< 1e-5 m`）。
   - 对多骨骼过渡关节（$w_{\max} < 0.9995$），按 90° 关节弯曲的 LBS 算子范数上界做解析限幅：$\text{amp}_{\text{safe}} = \min(\text{amp},\ \varepsilon_{\max} / (5(1 - w_{\max})))$（默认 $\varepsilon_{\max} = 1\text{ mm}$）；对含法线/切线增量（`deltaNormals`/`deltaTangents`）的 BlendShape 顶点自动置零振幅，避免关节裂缝与表情畸变。
2. **双抽头混乱映射表（2-Tap Shuffled LUT）**：
   - 256 项 `Perm[0..255]` 经 Fisher-Yates 洗牌后烘焙进 1 张 `256×1` `RGBAFloat` Point 纹理（仅 4 KB）。
   - 每个顶点在 `UV3` 携带 `(s1, amp, s2, 1.0)`，运行时按 8-bit 密钥 $k \in [0..255]$ 计算双索引 `idx1 = (s1 + k) % 256`、`idx2 = (s2 + 255 - k) % 256`，组合得到 $256 \times 256 = 65,536$ 种位移组合。
   - 密钥 $k = 0$（未初始化/剥离 Animator）或任意错误密钥 $k \neq k_{\text{target}}$ 均命中无关槽位，模型保持打乱状态。
3. **远端玩家同步安全（8-bit 同步 `Int`）**：
   - VRChat 中 `VRCAvatarParameterDriver` 仅在本地客户端执行。本插件在 FX 层使用标准 `AnimatorTransition`（`OasKey == targetKey` / `OasKey != targetKey`）切换 `Locked` 与 `Unlocked`，并在 `Unlocked` 中通过 8 条常值位动画片段（`1, 2, 4, 8, 16, 32, 64, 128`）在 `Direct BlendTree` 中累加还原精确密钥，**本地与远端玩家行为完全一致**。

---

## 安装与快速上手

### 1. 安装（Unity 2022.3 LTS + NDMF >= 1.6.0 + VRCSDK3 Avatars）
- **UPM 本地/Git 安装**：在 Unity Package Manager 中选择 `Add package from disk...` 指向本仓库 `package.json`，或直接通过 Git URL 引入。

### 2. 配置 Avatar
1. 在 Avatar 根节点（挂有 `VRCAvatarDescriptor` 与 `PipelineManager` 的对象）上添加组件：**`OpenAvatarShield/Avatar Shield Config`**。
2. 将目标渲染器的材质切换为内置 **`OpenAvatarShield/Toon`**，或按 [着色器一行接入指南](Shaders/Templates/lilToon_Integration_Guide.md) 将 `OpenAvatarShield.hlsl` 接入你自己的 `lilToon` / 自定义 Shader。
3. 正常使用 VRChat SDK 上传或进入 Play Mode 测试——NDMF 会在构建副本上自动完成打乱、LUT 绑定与 8-bit FX 注入，**不会修改工程里的原始资产**。

---

## 运行数学闭环验证测试

仓库自带零外部依赖的 IEEE-754 `float32` 验证脚本，可在无 Unity 环境下直接验证全链路数学精度与仓库完整性：

```bash
python3 Tests~/verify_math_roundtrip.py
```

---

## 坦诚的安全边界声明

- **定位**：本项目是一款**开源、免费、极低开销的防初级静态解包混淆器**（防止直接用解包工具拖出原始干净网格、或剥离着色器/Animator 后直接套用）。
- **关于蓝图绑定**：VRChat Avatars 3.0 禁止自定义运行期 C# 脚本，着色器与 Animator 在运行期无法读取当前模型的实时 `blueprintId`。本插件的蓝图绑定发生于 **NDMF 构建期**（由 `PipelineManager.blueprintId` 确定性派生该蓝图独立的 8-bit 密钥与 256 项映射表）。
- **关于客户端信任边界**：与所有纯离线客户端渲染保护方案一样，只要资产和着色器必须交付给本地 GPU 完成渲染，它提高的是静态提取与二次编辑门槛，而非具备外部密钥隔离的密码学不可逆加密。本项目选择以**接近零的性能代价**换取合理的防盗门槛，不向玩家显存和帧率收重税。

---

## License

[MIT License](LICENSE)
