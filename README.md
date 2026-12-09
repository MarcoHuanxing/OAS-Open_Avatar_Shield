# OpenAvatarShield (`develop` · `v0.2.0-dev`)

**零 CRT、零 LUT 贴图、非破坏式、MIT 开源的 VRChat NDMF 双对称加密 + OSC 密钥注入框架。**

`v0.2.0-dev` 在保留 `v0.1.0` 离线 LUT 兼容模式的同时，新增旗舰模式 **`OscDualSymmetric`**：
- **密文与密钥彻底物理隔离**：上传至 VRChat 的 `.vrca` 文件内**不存任何解锁密钥**（`defaultValue = 0`、`saved = false`，无任何硬编码对比条件）。
- **运行时真 `blueprintId` 校验**：配套零依赖 OSC 伴侣程序监听 VRChat UDP `9001` 端口的 `/avatar/change` 广播，仅当实时蓝图 ID 与本地认证加密密钥库匹配时，才通过 UDP `9000` 注入 56-bit 密钥。
- **零显存与极简 Animator**：内层采用 HLSL SM 4.0 原生 16 轮 **XTEA-64/128** 分组密码实时计算 TBN 顶点偏移，**0 张 CRT、0 张 LUT 贴图（0 KB 额外显存）、FX 仅 1 层 1 状态 0 转移 0 ParameterDriver**，本地与远端玩家 100% 同步。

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

### 2. 运行零依赖 OSC 伴侣程序（VRChat 开启 OSC）
```bash
python3 Companion/oas_osc_companion.py --vault OpenAvatarShieldVault/vault.oas.json
```
- 切换至已授权模型时自动通过 `/avatar/change` 校验蓝图 ID 并解锁；
- 控制台支持实时输入 `lock`（在公共房一键锁定隐藏模型）、`unlock`、`status`、`quit`。

---

## 自动化验证测试

```bash
# v0.1 离线 LUT 回归测试
python3 Tests~/verify_math_roundtrip.py

# v0.2 双对称加密 + 真实 UDP OSC 环回 + 56-bit XTEA 雪崩 & LBS 精度测试
python3 Tests~/verify_osc_dual_symmetric.py
```

---

## 坦诚的安全边界声明

- **离线 `.vrca` 窃取**：因 56-bit 密钥从未进入 `.vrca` 文件，离线获取 `.vrca` 无法静态还原网格。
- **在线同房边界**：当你开启 OSC 解锁并身处 VRChat 房间时，VRChat 网络层必须将同步参数分发给同房间客户端以完成正常渲染；建议在陌生公共房输入 `lock` 保持锁定，仅在好友/私密房解锁，并可随时重新上传自动轮换密钥。

---

## License

[MIT License](LICENSE)
