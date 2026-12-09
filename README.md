# OpenAvatarShield (`develop` · `v0.3.0-dev`)

**零 CRT、零 LUT 贴图、非破坏式、MIT 开源的 VRChat NDMF 双对称加密 + Windows OSC 桌面助手框架。**

`v0.3.0-dev` 核心特性：
- **双对称加密与 56-bit 密钥物理隔离**：`.vrca` 内不存任何解锁密钥（0 CRT、0 LUT 贴图、FX 1 层 1 状态透传）。
- **Windows 原生桌面 GUI（`Companion/启动OSC助手.bat`）**：零第三方依赖暗色 `tkinter/ttk` 窗体，一键加载 `vault.oas.json`、一键解锁/上锁、实时进度条动画、以及基于 VRChat REST API `isFriend` + `output_log_*.txt` 进出房监听的 **「仅好友可见」守卫**。
- **未解密双展示形态**：支持默认的 **崩碎网格态（`ShatteredMesh`）**，或切换为 **替代模型 + 浮动程序化解密进度条（`FallbackAndProgressBar`）**（解锁时 OSC 平滑推进 `0% → 100%`）。
- **0-CRT 分块贴图加密（可选）**：基于 4 轮 8-bit 平衡 Feistel 双射的 `16×16` 贴图洗牌 + 每块 6 向 RGB 通道置乱 + `tex2Dgrad` 无缝还原，0 CRT、0 LUT。
- **「棍木」整活名称混淆（可选）**：将非关键对象、资产与自定义形态键替换为 `棍木木棍棍木...` 混合字符串，同时**严格保留全部 100+ MMD 形态键、VRChat 基础口型/眨眼形态键、MMD `Body` 与 Humanoid 骨骼**并自动重写动画曲线。
- **`lilToon` 零手改自动附带组件**：一键生成 10 种原版 `lilToon` 变体，保留全部 700+ 属性与原版 Inspector。

---

## 架构对比

| 维度 | 传统重型 CRT 方案 | OpenAvatarShield v0.1 (`OfflineLut`) | **OpenAvatarShield v0.2 (`OscDualSymmetric`)** |
| --- | --- | --- | --- |
| **密钥存放位置** | 离线内嵌于 `.vrca` | 离线内嵌于 `.vrca` | **仅存佩戴者本地认证加密密钥库（绝不入包）** |
| **离线防盗强度** | 客户端白盒混淆 | 防初级解包混淆 | **$2^{56}$ 密码学隔离（无密钥离线不可解）** |
| **运行时蓝图校验** | 不支持 | 构建期派生 | **支持（OSC `9001` `/avatar/change` 实时校验）** |
| **CRT / LUT 显存** | ~42 MB（12 张轮询 CRT） | 4 KB（1 张 LUT，0 CRT） | **0 KB（0 CRT，0 LUT 贴图）** |
| **同步参数预算** | 48 / 256 bits | 8 / 256 bits（1 Int） | **64 / 256 bits（8 Synced Floats → 56-bit 密钥）** |
| **FX / Action 状态机** | 319 Action + 289 Driver | 1 FX 层 / 2 状态 | **1 FX 层 / 1 状态 / 0 转移 / 0 Driver** |
| **渲染器侵入性** | 掏空 Body + 6 粒子假身 | 保留原生 `SkinnedMeshRenderer` | **保留原生 `SkinnedMeshRenderer` 与 BlendShape** |

---

## 双对称加密 + OSC 数据流

```mermaid
flowchart LR
    subgraph PC["佩戴者本地电脑 (绝不进入 Assets/ 与 .vrca)"]
        V["vault.oas.json\n外层对称加密: PBKDF2-HMAC-SHA256\n+ HMAC-SHA256-CTR + Encrypt-then-MAC"] --> APP["Companion/oas_osc_companion.py\n监听 UDP 9001 /avatar/change"]
    end

    VRC9001["VRChat OSC (UDP 9001)\n实时广播当前 blueprintId"] --> APP
    APP -->|"蓝图校验通过 -> 发送 8x Float\n/avatar/parameters/OAS_K_xxxx_0..7"| VRC9000["VRChat OSC (UDP 9000)"]

    subgraph AVATAR[".vrca 模型端 (不含任何密钥)"]
        VRC9000 --> FX["FX 极简透传层\n1 层 / 1 状态 / 0 转移 / 0 Driver\nDirect BlendTree (8 Clip) -> _OasKey0..7"]
        FX --> VS["OpenAvatarShieldOsc.hlsl (SM 4.0)\n内层对称加密: 16 轮 XTEA-64/128\n(UV3 24-bit Nonce + 56-bit Key) -> TBN 还原"]
    end
```

---

## 快速使用指南

### 1. Unity 端配置（NDMF >= 1.6.0 + VRCSDK3 Avatars）
1. 在 Unity Package Manager 中通过 `Add package from disk...` 选择本仓库 [package.json](package.json)。
2. 在 Avatar 根节点挂载 `OpenAvatarShield/Avatar Shield Config`，模式保持默认 **`OscDualSymmetric`**。
3. 在 Inspector 密码框输入本地密钥库口令（存入 `EditorPrefs`，绝不写入场景或 `.vrca`）。
4. **着色器零手改接入（支持 `lilToon` 自动无损附带）**：
   - 若模型使用原版 **`lilToon`**，保持默认勾选 `autoAdaptLilToon = true` 并点一下 Inspector 中的 **「生成 / 刷新 lilToon 附带着色器」**，NDMF 会在构建时自动无损适配 10 种常用 `lilToon` 变体（含 `Opaque`/`Cutout`/`Transparent`/`Outline`），保留全部 700+ 属性与原版面板；
   - 若使用非 `lilToon` 材质，可切换为内置 **`OpenAvatarShield/Toon (OSC XTEA)`** 或按 [接入指南](Shaders/Templates/lilToon_Integration_Guide.md) 一行接入。
5. 正常上传 Avatar：NDMF 会自动生成随机 56-bit 密钥并写入项目根目录外的 `OpenAvatarShieldVault/vault.oas.json`（强制拒绝写入 `Assets/`）。

### 2. 运行 Windows 原生 OSC 桌面助手（VRChat 开启 OSC）
- **Windows 推荐（双击启动原生桌面 GUI）**：直接双击 `Companion\启动OSC助手.bat`，或运行：
  ```powershell
  python Companion\oas_osc_ui.py
  ```
- **命令行/无桌面环境**：`python3 Companion/oas_osc_ui.py --web`（本地 Web 仪表盘）或 `python3 Companion/oas_osc_companion.py --vault OpenAvatarShieldVault/vault.oas.json`。
- 切换至已授权模型时自动通过 `/avatar/change` 校验蓝图 ID、推进进度条并解锁；可在「好友可见」页导入 VRChat Friends API JSON 或维护本地白名单开启自动上锁。

---

## 自动化验证测试

```bash
python3 Tests~/verify_math_roundtrip.py       # v0.1 离线 LUT 回归
python3 Tests~/verify_osc_dual_symmetric.py   # v0.2 双对称 + UDP OSC 环回 + 56-bit 雪崩
python3 Tests~/verify_liltoon_adapter.py      # lilToon 无损附带适配 + UV3/UV4 校验
python3 Tests~/verify_v03_features.py         # v0.3 Feistel 贴图 + 棍木 MMD 保留 + isFriend + UI 校验
```

---

## 坦诚的安全边界声明

- **离线 `.vrca` 窃取**：因 56-bit 密钥从未进入 `.vrca` 文件，离线获取 `.vrca` 无法静态还原网格。
- **在线同房边界**：当你开启 OSC 解锁并身处 VRChat 房间时，VRChat 网络层必须将同步参数分发给同房间客户端以完成正常渲染；建议在陌生公共房输入 `lock` 保持锁定，仅在好友/私密房解锁，并可随时重新上传自动轮换密钥。

---

## License

[MIT License](LICENSE)
