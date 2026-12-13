# lilToon 自动附带与自定义着色器接入指南

---

## 一、lilToon 用户：零手改自动附带模式（推荐）

如果你的工程安装了 **lilToon**（无论通过 VCC/VPM 安装在 `Packages/jp.lilxyzw.liltoon`，还是 `.unitypackage` 安装在 `Assets/lilToon`），**完全不需要手动改任何材质或写 Shader 代码**：

1. 平时继续 **100% 使用原版 `lilToon`**（支持 `Opaque` / `Cutout` / `Transparent` / `OnePassTransparent` / `TwoPassTransparent` 及其全部 `+Outline` 共 10 种常用变体）。
2. 在 Avatar 根节点挂载 `OpenAvatarShield/Avatar Shield Config`，保持默认勾选 **`autoAdaptLilToon = true`**。
3. 在 Inspector 中点一下 **「生成 / 刷新 lilToon 附带着色器」**（或顶部菜单 `Tools > OpenAvatarShield > Generate lilToon Companion Shaders`），插件会在 `Assets/OpenAvatarShield_Generated/lilToon/` 下按官方 `.lilcontainer` 规范生成完全匹配当前版本 `lilToon` 的附带变体，保留原版 `lilToonInspector` 与全部材质属性。
4. 构建/上传时，NDMF 在内存中无损克隆材质并切换到附带变体（零 `AssetDatabase` 写入，兼容 Material Variant），原工程零改动。

### lilToon 附带着色器 v1.2（`OAS_LILTOON_GEN_1_2`）钩子说明

- **顶点输入需求**：声明 `LIL_REQUIRE_APP_NORMAL`、`LIL_REQUIRE_APP_TANGENT`、`LIL_REQUIRE_APP_TEXCOORD0`、`LIL_REQUIRE_APP_TEXCOORD3`、`LIL_REQUIRE_APP_TEXCOORD4`。
- **UV3/UV4 拆分重组**：`lilToon` 的 `appdata` 中 `uv3` 与 `uv4` 均为 `float2`。`MeshScramblePass` 同时写入 `UV3 = float4(nonce0, amp, nonce1, active)` 与 `UV4 = float2(nonce1, active)`，在 `LIL_CUSTOM_VERTEX_OS` 中通过 `float4(input.uv3, input.uv4)` 无损重组。
- **DX11 FXC `inout` 别名防护**：在 `LIL_CUSTOM_VERTEX_OS` 中同步更新 `positionOS.xyz` 与 `input.positionOS.xyz`（`LIL_PASS_MOTIONVECTORS` 下安全跳过）。
- **顶点阶段 UV0 与 `_MainTex_ST` 统一还原（修复描边遮罩错位）**：在 `LIL_CUSTOM_VERTEX_OS` 中先还原 `input.uv0` 与 `uvMain` 的 UV0 加密偏移，再当 `_OasMatObfuscated` 位 0 为 1 时直接于顶点阶段调用 `OasOscDecryptMainUv(uvMain, ...)` 还原 `uvMain`。这样 Forward、Outline（`_OutlineWidthMask` / `_OutlineTex`）、ShadowCaster、DepthOnly 等全部 Pass 都能拿到精确的原始 `uvMain`，彻底消除嘴部/眼高光/睫毛处描边遮罩错位问题。
- **0-CRT 贴图与材质还原（`OVERRIDE_MAIN`）**：
  - 在 `LIL_CUSTOM_TEXTURES` 中声明 `TEXTURE2D(_OasMainTex)`（复用 `sampler_MainTex`，零额外采样器槽位）。
  - 在 `OVERRIDE_MAIN` 中：若 `_OasTexEncrypted > 0.5` 则用 `LIL_SAMPLE_2D_GRAD(_OasMainTex, sampler_MainTex, ...)` 执行 16×16 Feistel + RGB 逆置乱采样，否则调用 `LIL_GET_MAIN_TEX`（确保 `_MainTex` 与 `sampler_MainTex` 永远不会被编译器剔除）；随后调用 `LIL_APPLY_MAIN_TONECORRECTION` 并乘以还原后的 `_Color`。
  - 对于 Cutout/Transparent 材质，`TextureScramblePass` 会自动向 `_MainTex` 写入保留 Alpha 通道的随机噪点占位图，确保 Outline 与 ShadowCaster Pass 的 Alpha 裁剪不会出现黑块。

---

## 二、自定义非 lilToon 着色器：一行接入（`#pragma target 4.0`）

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
3. 如需接入 0-CRT 分块贴图加密，可额外引入 `OpenAvatarShieldTex.hlsl` 并调用 `OasSampleEncryptedTex2D(...)`（参考内置 [OpenAvatarShieldOscToon.shader](../Shaders/OpenAvatarShieldOscToon.shader)）。
