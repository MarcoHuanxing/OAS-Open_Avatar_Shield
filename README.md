# OpenAvatarShield (`v1.0.0`)

**零 CRT、零 LUT 贴图、非破坏式、MIT 开源的 VRChat NDMF 密钥本地隔离 + OSC 实时解锁框架。**

核心特性：
- **56-bit XTEA-64/128 密钥本地隔离 + OSC 实时解锁**：`.vrca` 内不存任何解锁密钥（0 CRT、0 LUT 贴图、FX 1 层 1 状态 Direct BlendTree 透传）。
- **绑定姿态骨骼缩放自适应补偿**：构建期自动读取每根骨骼的 `bone.localToWorldMatrix * bindpose`，对等比/非等比缩放骨骼精确预补偿，并安全跳过退化/镜像骨骼与未适配子网格，防止局部炸刺。
- **`lilToon` 零手改自动附带组件 + 0-CRT 贴图/UV0/材质防回退**：一键生成 10 种原版 `lilToon` `.lilcontainer` 变体，支持 `16×16` Feistel 分块贴图加密、`_OasMainTex` 槽位隔离（原版 `_MainTex` 仅留 16×16 占位噪点）、64 倍数 DXT5 压缩、UV0 顶点域可逆加密，以及自动跳过动画属性的静态 `_Color` / `_MainTex_ST` 可逆混淆，防止直接倒回原版 `lilToon` 还原贴图。
- **棍木全量整活混淆（可选）**：支持混淆非白名单 BlendShape、非骨骼物体、Animator 动画层/状态机/状态/混合树、局部非同步参数及全部克隆资产名（严格保留 148 个 MMD 表情键、Viseme/眨眼、Body、骨骼/PhysBone/AvatarMask 及 `proxy_*` 占位动画）。
- **现代化 Windows OSC 桌面助手（`Companion/启动OSC助手.bat`）**：采用 `customtkinter` 现代暗色圆角侧边栏桌面界面（无依赖环境自动回退至现代化本地 Web 仪表盘），一键解锁本地加密密钥库 `vault.oas.json`、一键解锁/上锁、实时进度条，以及基于 VRChat REST API `isFriend` + `output_log_*.txt` 的 **「仅好友可见」守卫**。
- **未解密双展示形态**：支持默认的 **崩碎网格态（`ShatteredMesh`）**，或切换为 **替代模型（默认 VRC 机器人）+ 浮动程序化解密进度条（`FallbackAndProgressBar`）**。

---

## 架构对比

| 维度 | 传统重型 CRT 方案 | **OpenAvatarShield v1.0.0 (`OSC XTEA`)** |
| --- | --- | --- |
| **密钥存放位置** | 离线内嵌于 `.vrca` | **仅存佩戴者本地认证加密密钥库（绝不入包）** |
| **离线防盗强度** | 客户端白盒混淆 | **$2^{56}$ 密码学隔离（无密钥离线不可解）** |
| **运行时蓝图校验** | 不支持 | **支持（OSC `9001` `/avatar/change` 实时校验）** |
| **CRT / LUT 显存** | ~42 MB（12 张轮询 CRT） | **0 KB（0 CRT，0 LUT 贴图）** |
| **同步参数预算** | 48 / 256 bits | **64 / 256 bits（8 Synced Floats → 56-bit 密钥）** |
| **FX / Action 状态机** | 319 Action + 289 Driver | **1 FX 层 / 1 状态 / 0 转移 / 0 Driver** |
| **渲染器侵入性** | 掏空 Body + 6 粒子假身 | **保留原生 `SkinnedMeshRenderer` 与 BlendShape** |

---

## 密钥本地隔离 + OSC 实时解锁数据流

```mermaid
flowchart LR
    subgraph PC["佩戴者本地电脑 (绝不进入 .vrca)"]
        V["vault.oas.json\n本地密钥库加密: PBKDF2-HMAC-SHA256\n+ HMAC-SHA256-CTR + Encrypt-then-MAC"] --> APP["Companion/oas_osc_ui.py\n监听 UDP 9001 /avatar/change"]
    end

    VRC9001["VRChat OSC (UDP 9001)\n实时广播当前 blueprintId"] --> APP
    APP -->|"蓝图校验通过 -> 发送 8x Float\n/avatar/parameters/OAS_K_0..7"| VRC9000["VRChat OSC (UDP 9000)"]

    subgraph AVATAR[".vrca 模型端 (不含任何密钥)"]
        VRC9000 --> FX["FX 极简透传层\n1 层 / 1 状态 (WD ON) / 0 转移 / 0 Driver\nDirect BlendTree (8x Simple1D) -> _OasKey0..7"]
        FX --> VS["OpenAvatarShieldOsc.hlsl + Tex.hlsl (SM 4.0)\n16 轮 XTEA-64/128 顶点/UV0/材质还原\n+ 16x16 Feistel 0-CRT 贴图还原"]
    end
```

---

## 快速使用指南

### 1. Unity 端配置（NDMF >= 1.6.0 + VRCSDK3 Avatars）
1. 在 Unity Package Manager 中通过 `Add package from disk...` 选择本仓库 [package.json](package.json)。
2. 在 Avatar 根节点挂载 `OpenAvatarShield/Avatar Shield Config`。
3. 在 Inspector 密码框输入本地密钥库口令（仅存入本机 `EditorPrefs`，绝不写入场景或 `.vrca`）。
4. **着色器零手改接入（支持 `lilToon` 自动无损附带）**：
   - 若模型使用原版 **`lilToon`**，保持默认勾选 `autoAdaptLilToon = true` 并点一下 Inspector 中的 **「生成 / 刷新 lilToon 附带着色器」**，NDMF 会在构建时自动无损适配 10 种常用 `lilToon` 变体（并支持 0-CRT 贴图加密、槽位隔离、UV0 加密与材质参数混淆）；
   - 若使用非 `lilToon` 材质，可切换为内置 **`OpenAvatarShield/Toon (OSC XTEA)`**（支持 `_OasDebugMode` 诊断视图）或按 [接入指南](Shaders/Templates/lilToon_Integration_Guide.md) 一行接入。
5. **Play Mode 本地预览**：勾选 **「允许 Play Mode 本地预览解锁」** 后按 Play 即可直接预览解锁后的平滑模型（正式上传 VRChat 时强制锁定为 0，绝不泄露密钥）。
6. 正常上传 Avatar：NDMF 会自动生成随机 56-bit 密钥并加密写入本地 `OpenAvatarShieldVault/vault.oas.json`。

### 2. 运行 Windows OSC 本地密钥解锁助手（VRChat 开启 OSC）
- **Windows 推荐（双击启动现代化桌面 GUI）**：直接双击 `Companion\启动OSC助手.bat`（首次运行自动安装轻量化 `customtkinter` 现代 UI 库，离线则自动打开现代化本地 Web 应用界面），或手动运行：
  ```powershell
  pip install -r Companion\requirements.txt
  python Companion\oas_osc_ui.py
  ```
- **命令行/无桌面环境**：`python3 Companion/oas_osc_ui.py --ui web`（现代化本地 Web 仪表盘）或 `python3 Companion/oas_osc_companion.py --vault OpenAvatarShieldVault/vault.oas.json`。
- 切换至已授权模型时自动通过 `/avatar/change` 校验蓝图 ID、推进进度条并解锁；可在「好友守卫」页导入 VRChat Friends API JSON 或维护本地白名单开启自动上锁。

---

## 自动化验证测试

```bash
python3 Tests~/verify_osc_dual_symmetric.py   # 密钥库加密 + UDP OSC + XTEA/LBS/骨骼缩放补偿 + 静态校验
python3 Tests~/verify_liltoon_adapter.py      # lilToon 无损附带适配 + UV3/UV4 + 贴图/UV0/材质宏校验
python3 Tests~/verify_features.py             # Feistel 贴图 + UV0/材质防回退 + 棍木混淆 + isFriend + UI/API 校验
```

---

## 坦诚的安全边界声明

- **离线 `.vrca` 窃取**：因 56-bit 密钥从未进入 `.vrca` 文件，离线获取 `.vrca` 无法静态还原网格、贴图、UV0 与被混淆的材质参数。
- **在线同房边界**：当你开启 OSC 解锁并身处 VRChat 房间时，VRChat 网络层必须将同步参数分发给同房间客户端以完成正常渲染；建议在陌生公共房点击「一键上锁」保持锁定，仅在好友/私密房解锁，并可随时重新上传自动轮换密钥。

---

## License

[MIT License](LICENSE)
