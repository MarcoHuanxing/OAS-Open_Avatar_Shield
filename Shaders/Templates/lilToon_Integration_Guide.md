# lilToon 与自定义着色器接入指南

---

## 一、lilToon 用户：零手改自动附带模式（推荐）

如果你的工程安装了 **lilToon**（无论通过 VCC/VPM 安装在 `Packages/jp.lilxyzw.liltoon`，还是旧版 `.unitypackage` 安装在 `Assets/lilToon`），**完全不需要手动改任何材质或写 Shader 代码**：

1. 平时继续 **100% 使用原版 `lilToon`**（支持 `Opaque` / `Cutout` / `Transparent` / `OnePassTransparent` / `TwoPassTransparent` 及其全部 `+Outline` 共 10 种常用变体）。
2. 在 Avatar 根节点挂载 `OpenAvatarShield/Avatar Shield Config`，保持默认勾选 **`autoAdaptLilToon = true`**。
3. 在 Inspector 中点一下 **「生成 / 刷新 lilToon 附带着色器」**（或顶部菜单 `Tools > OpenAvatarShield > Generate lilToon Companion Shaders`），插件会自动按你本机安装的 `lilToon` 源码在 `Assets/OpenAvatarShield_Generated/lilToon/` 下生成完全匹配版本的附带变体，保留原版 `lilToonInspector` 与全部 700+ 属性。
4. 点上传时 NDMF 自动将构建副本上的 `lilToon` 材质无损切到对应附带变体，原工程材质零改动、零丢失。

> **技术细节**：`lilToon` 的 `appdata` 中 `uv3` 与 `uv4` 均为 `float2`（而非 `float4`）。`MeshScramblePass` 会同时写入 `UV3 = float4(nonce0, amp, nonce1, 1.0)` 与 `UV4 = float2(nonce1, 1.0)`，在 `LIL_CUSTOM_VERTEX_OS` 中通过 `float4(input.uv3, input.uv4)` 无损重组，并通过 `#define OAS_SKIP_UNIFORM_DECLARATIONS` 与 `OasOscDecryptVertexWithParams(...)` 避免与 `lilToon` 的 `UnityPerMaterial` CBUFFER 冲突。

---

## 二、自定义非 lilToon 着色器：一行接入

### 模式 A（v0.2 推荐）：双对称 OSC XTEA 模式（`#pragma target 4.0`）

1. 在 `Properties {}` 中声明：
   ```hlsl
   _OasKey0 ("OAS Key Limb 0", Range(0, 127)) = 0
   _OasKey1 ("OAS Key Limb 1", Range(0, 127)) = 0
   _OasKey2 ("OAS Key Limb 2", Range(0, 127)) = 0
   _OasKey3 ("OAS Key Limb 3", Range(0, 127)) = 0
   _OasKey4 ("OAS Key Limb 4", Range(0, 127)) = 0
   _OasKey5 ("OAS Key Limb 5", Range(0, 127)) = 0
   _OasKey6 ("OAS Key Limb 6", Range(0, 127)) = 0
   _OasKey7 ("OAS Key Limb 7", Range(0, 127)) = 0
   _OasSaltLo ("OAS Public Salt Lo (24-bit)", Float) = 0
   _OasSaltHi ("OAS Public Salt Hi (24-bit)", Float) = 0
   _OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0
   ```
2. 引入头文件并在 `ForwardBase` / `ForwardAdd` / `ShadowCaster` 三个 Pass 的顶点函数开头调用：
   ```hlsl
   #include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShieldOsc.hlsl"
   OAS_OSC_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
   ```

### 模式 B（v0.1 兼容）：离线 LUT 模式

1. 在 `Properties {}` 中声明：
   ```hlsl
   [NoScaleOffset] _OasPermLUT ("OAS Permutation LUT", 2D) = "black" {}
   _OasKey ("OAS 8-bit Key", Range(0, 255)) = 0
   _OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0
   ```
2. 引入头文件并在三 Pass 顶点函数开头调用：
   ```hlsl
   #include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"
   OAS_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
   ```
