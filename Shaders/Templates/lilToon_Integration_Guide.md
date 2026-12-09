# 着色器一行接入指南（支持 v0.2 OSC XTEA 模式与 v0.1 Offline LUT 模式）

---

## 模式一（推荐 · v0.2）：双对称 OSC XTEA 模式（0 CRT、0 LUT 贴图、56-bit 密钥）

> 要求 `#pragma target 4.0`（支持原生 `uint32` 位运算，所有 PC VRChat 显卡均兼容）。

### 1. 在 `Properties {}` 中声明属性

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

### 2. 引入头文件并在顶点着色器开头调用 `OAS_OSC_DECRYPT_VERTEX`

```hlsl
#include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShieldOsc.hlsl"
```

- **lilToon Custom Shader**：在 `lilCustomShaderInsert.hlsl` 中：
  ```hlsl
  #define LIL_REQUIRE_APP_TEXCOORD3
  #define LIL_CUSTOM_VERTEX_OS \
      OAS_OSC_DECRYPT_VERTEX(input.positionOS, input.normalOS, input.tangentOS, input.uv3);
  ```
- **自定义 Vertex/Fragment Shader**（务必在 `ForwardBase`、`ForwardAdd` 和 `ShadowCaster` 三个 Pass 均调用）：
  ```hlsl
  OAS_OSC_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
  ```

---

## 模式二（v0.1 兼容）：离线 LUT 模式（0 CRT、4 KB LUT、8-bit Int）

### 1. 在 `Properties {}` 中声明 3 个属性

```hlsl
[NoScaleOffset] _OasPermLUT ("OAS Permutation LUT", 2D) = "black" {}
_OasKey ("OAS 8-bit Key", Range(0, 255)) = 0
_OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0
```

### 2. 引入头文件并调用 `OAS_DECRYPT_VERTEX`

```hlsl
#include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"
// 在 ForwardBase / ForwardAdd / ShadowCaster 顶点函数开头：
OAS_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
```
