# lilToon 与自定义着色器接入指南

---

## 一、lilToon 用户：零手改自动附带模式（推荐）

如果你的工程安装了 **lilToon**（无论通过 VCC/VPM 安装在 `Packages/jp.lilxyzw.liltoon`，还是 `.unitypackage` 安装在 `Assets/lilToon`），**完全不需要手动改任何材质或写 Shader 代码**：

1. 平时继续 **100% 使用原版 `lilToon`**（支持 `Opaque` / `Cutout` / `Transparent` / `OnePassTransparent` / `TwoPassTransparent` 及其全部 `+Outline` 共 10 种常用变体）。
2. 在 Avatar 根节点挂载 `OpenAvatarShield/Avatar Shield Config`，保持默认勾选 **`autoAdaptLilToon = true`**。
3. 在 Inspector 中点一下 **「生成 / 刷新 lilToon 附带着色器」**（或顶部菜单 `Tools > OpenAvatarShield > Generate lilToon Companion Shaders`），插件会自动按本机安装的 `lilToon` 在 `Assets/OpenAvatarShield_Generated/lilToon/` 下生成完全匹配版本的 `.lilcontainer` 附带变体，保留原版 `lilToonInspector` 与全部属性。
4. 构建/上传时 NDMF 会在内存中自动将构建副本上的 `lilToon` 材质无损切到对应附带变体，原工程材质零改动、零丢失。
5. **可选防回退增强**：在 Inspector 中可按需开启 **0-CRT 分块贴图加密 + `_OasMainTex` 槽位隔离**、**UV0 顶点域加密**、以及 **未动画化材质参数（`_Color` / `_MainTex_ST`）可逆混淆**，即使模型被提取后强行切回原版 `lilToon`，也只能看到 16×16 占位图与破碎 UV。

> **技术细节**：`lilToon` 的 `appdata` 中 `uv3` 与 `uv4` 均为 `float2`。`MeshScramblePass` 同时写入 `UV3 = float4(nonce0, amp, nonce1, 1.0)` 与 `UV4 = float2(nonce1, 1.0)`，在 `LIL_CUSTOM_VERTEX_OS` 中通过 `float4(input.uv3, input.uv4)` 无损重组，同步写回 `positionOS.xyz` / `input.positionOS.xyz` 与 `input.uv0` / `uvMain`；在 `OVERRIDE_MAIN` 中通过 `LIL_SAMPLE_2D_GRAD(_OasMainTex, sampler_MainTex, ...)` 实现 0-CRT 无缝 Feistel 贴图还原并保留 `LIL_GET_MAIN_TEX` 与 `LIL_APPLY_MAIN_TONECORRECTION`。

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
