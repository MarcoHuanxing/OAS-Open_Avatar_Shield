# 着色器一行接入指南（lilToon / 自定义 Shader / Surface Shader）

`OpenAvatarShield.hlsl` 不依赖任何第三方渲染库、不需要 `CustomRenderTexture`，任何 Unity Built-in RP 着色器只需 **3 步** 即可接入。

---

## 第一步：在 `Properties {}` 中声明 3 个标准属性

```hlsl
[NoScaleOffset] _OasPermLUT ("OAS Permutation LUT", 2D) = "black" {}
_OasKey ("OAS 8-bit Key", Range(0, 255)) = 0
_OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0
```

> `MeshScramblePass` 会自动检查材质是否包含 `_OasPermLUT` 属性；只有包含该属性的材质才会被启用网格打乱与 8-bit 密钥驱动。

---

## 第二步：引入头文件并在顶点着色器开头调用 `OAS_DECRYPT_VERTEX`

```hlsl
#include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"
```

### 场景 A：lilToon Custom Shader（推荐）

在 `lilCustomShader` 模板中：
1. 在 `lilCustomShaderProperties.lilblock` 中添加第一步的 3 个属性。
2. 在 `lilCustomShaderDatas.lilblock` 中添加：
   ```hlsl
   #include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"
   ```
3. 在 `lilCustomShaderInsert.hlsl` 中挂入 `LIL_CUSTOM_VERTEX_OS` 钩子（会自动作用于主 Pass、Outline 与 ShadowCaster）：
   ```hlsl
   #define LIL_REQUIRE_APP_TEXCOORD3
   #define LIL_CUSTOM_VERTEX_OS \
       OAS_DECRYPT_VERTEX(input.positionOS, input.normalOS, input.tangentOS, input.uv3);
   ```

### 场景 B：自定义 Vertex / Fragment Shader

确保 `appdata` 结构体包含 `NORMAL`、`TANGENT` 和 `TEXCOORD3`（或你在 `ShieldOptions.metadataUvChannel` 中配置的通道），并在 **`ForwardBase`、`ForwardAdd` 和 `ShadowCaster`** 三个 Pass 的顶点函数最前面调用：

```hlsl
struct appdata
{
    float4 vertex    : POSITION;
    float3 normal    : NORMAL;
    float4 tangent   : TANGENT;
    float2 uv        : TEXCOORD0;
    float4 texcoord3 : TEXCOORD3;
};

v2f vert(appdata v)
{
    OAS_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
    // ...后续原有顶点变换逻辑保持不变
}
```

> **重要提醒**：切勿遗漏 `ShadowCaster` Pass，否则模型本体正常但地面投影会呈现未解密的打乱轮廓。

### 场景 C：Unity Surface Shader

在 `#pragma surface` 中添加 `vertex:vert`：

```hlsl
#pragma surface surf Standard fullforwardshadows vertex:vert addshadow

#include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"

void vert(inout appdata_full v)
{
    OAS_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
}
```
