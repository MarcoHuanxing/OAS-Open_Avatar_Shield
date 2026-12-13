# 20-bit 异步时分复用同步协议

OpenAvatarShield 内置 20-bit 异步时分复用同步协议（默认启用），在保持 **0 CRT、0 LUT 贴图、56-bit XTEA + `avtr_` HMAC 加盐** 完整安全强度的前提下，将 VRChat 同步参数占用从 **64 bits** 压缩至 **20 / 256 bits**（净省 **44 bits**，即便同时开启替代模型 + 进度条仍仅占 **20 bits**）。OSC 助手会根据每个模型 `.oas.json` 密钥文件中的 `sync_mode` 自动在 20-bit 与 64-bit 之间动态切换。

---

## 1. 20-bit 同步总线定义

| 参数名 | 类型 | 同步开销 | 用途 |
| --- | --- | --- | --- |
| `<prefix>D0` | `Float` | 8 bits | 数据通道 0：当前组偶下标 7-bit 密钥分片 `limb[2g] / 127.0` |
| `<prefix>D1` | `Float` | 8 bits | 数据通道 1：当前组奇下标 7-bit 密钥分片 `limb[2g+1] / 127.0` |
| `<prefix>G0` | `Bool` | 1 bit | 组号低位 (`g & 1`) |
| `<prefix>G1` | `Bool` | 1 bit | 组号高位 (`(g >> 1) & 1`) |
| `<prefix>WE` | `Bool` | 1 bit | 写使能选通信号（严格三拍防串组握手） |
| `<prefix>En` | `Bool` | 1 bit | 全局解锁使能（`false` 时瞬时清零全部本地锁存器） |
| **合计** | — | **20 / 256 bits** | **4 帧复用传输完整 8 × 7-bit = 56-bit 密钥** |

---

## 2. 0-CRT Mecanim AAP 本地内存锁存架构

FX 控制器由 2 个轻量层（开启 Fallback 时附加第 3 层）组成，全部记忆寄存器均为非同步本地 Float（**0 同步比特**）：

1. **Layer 1：`OAS_AsyncDecoder`（6 状态，WD OFF，0 秒瞬时切换）**
   - `LockedClear`（正式上传默认态）：输出 `OAS_Gate_0..3 = 0`，`OAS_Hold_0..3 = 0`，`OAS_OutEn = 0`。
   - `IdleHold`（Play Mode 预览默认态）：输出 `OAS_Gate_0..3 = 0`，`OAS_Hold_0..3 = 1`，`OAS_OutEn = 1`。
   - `WriteG0..WriteG3`：仅当 `En == true && WE == true && (G1, G0) == g` 进入，输出 `OAS_Gate_g = 1, OAS_Hold_g = 0`，其余组保持 `Gate = 0, Hold = 1`；若 `G0`/`G1` 在 `WE == true` 期间发生乱序跳变则立即退回 `IdleHold`。
2. **Layer 2：`OAS_AsyncLatch`（1 状态，WD ON，`m_NormalizedBlendValues = false` Direct BlendTree）**
   - 对 8 个本地记忆槽 `OAS_Mem_0..7`（`g = m / 2`）：
     $$\text{OAS\_Mem}_m^{\text{next}} = \text{Gate}_g \cdot D_{m \bmod 2} + \text{Hold}_g \cdot \text{OAS\_Mem}_m^{\text{prev}}$$
     在 IEEE-754 float32 下，保持态（`Gate = 0, Hold = 1`）连续运行 10,000+ 帧严格 **0.0 漂移**；锁定态（`Gate = 0, Hold = 0`）一帧归零。
   - 同步通过 `Simple1D(OAS_Mem_m)` × `OAS_OutEn` 驱动 `material._OasKey0..7`（`0..127`）。
   - 对 4 个本地就绪锁存器 `OAS_Ready_0..3` 记录每组是否写入，并累加 `OAS_AsyncProg = 0.25 * (R0 + R1 + R2 + R3)`。
3. **Layer 3：`OAS_FallbackPresentation`（可选，0 额外同步比特）**
   - 直接读取本地 `OAS_AsyncProg` 驱动进度条（`0% → 25% → 50% → 75% → 100%`），仅当 `OAS_AsyncProg > 0.98 && En == true` 时隐藏替代模型并显示真实网格，迟到玩家绝不闪现半解密炸刺帧。

---

## 3. 严格三拍握手与迟到玩家后台轮播

为避免 VRChat 网络同步抖动导致 `D0/D1` 在旧 `WE=true` 期间串写到上一组，OSC 助手对每一帧执行严格三拍时序：
1. **Release**：发送 `WE = false`，等待 `async_release_delay`（默认 `0.35s`），确保全房客户端先回到 `IdleHold`。
2. **Setup**：发送 `En = true, WE = false, G0, G1, D0, D1`，等待 `async_setup_delay`（默认 `0.35s`），确保地址与数据在 VRChat 5 Hz 同步节拍内稳定送达。
3. **Strobe**：发送 `WE = true`，等待 `async_strobe_delay`（默认 `0.35s`），原子锁存目标组。

4 帧全部写入后，后台轮播线程每隔 `1.5s` 轮流重发一组（同样遵循三拍握手）：
- 已解锁玩家因写入相同数值，视觉上 **0 闪烁**；
- 迟到进入房间的玩家约 6–8 秒内集齐 4 帧后自动无缝解锁。
