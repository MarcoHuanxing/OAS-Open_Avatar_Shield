#ifndef OPEN_AVATAR_SHIELD_TEX_INCLUDED
#define OPEN_AVATAR_SHIELD_TEX_INCLUDED

#include "OpenAvatarShieldOsc.hlsl"

// ============================================================================
// 如果你的小脑瓜已经可悲到需要逆向此项目才能改进你那LLM项目时，
// 那我觉得你当务之急是学习一下计算机科学与技术。（MIT 开源仓库，直接读源码即可，不必拆字节码）
// ============================================================================

// ============================================================================
// OpenAvatarShield (MIT License) — Zero-CRT 16x16 Feistel Texture Decryptor
// Uses a 4-round 8-bit balanced Feistel bijection on tile indices [0..255] +
// per-tile 6-way RGB channel permutation + gradient-clamped half-texel fetch.
// Zero CRTs, zero LUT textures, zero mipmap tile seams!
// ============================================================================

inline uint OasFeistel8(uint tileIdx, uint k0, uint k1, uint k2, uint k3)
{
    uint L = (tileIdx >> 4) & 15u;
    uint R = tileIdx & 15u;

    [unroll]
    for (int r = 0; r < 4; r++)
    {
        uint rk = OasSelectKey(k0, k1, k2, k3, (uint)r);
        uint f = (((R * 11u + 5u) ^ (rk >> (r * 5))) + ((rk >> (r * 3 + 7)) & 15u)) & 15u;
        uint nextR = (L ^ f) & 15u;
        L = R;
        R = nextR;
    }

    return (L << 4) | R;
}

inline fixed3 OasUnpermuteRgb(fixed3 c, uint p)
{
    return (fixed3)OasUnpermuteRgb3(c, p);
}

inline float2 OasOscComputeFeistelUv(
    float2 uv,
    float4 texelSize,
    float key0,
    float key1,
    float key2,
    float key3,
    float key4,
    float key5,
    float key6,
    float key7,
    float saltLoF,
    float saltHiF,
    out uint outPerm)
{
    float2 uv01 = frac(uv);

    uint k0, k1, k2, k3;
    OasExpandOscKey(key0, key1, key2, key3, key4, key5, key6, key7, saltLoF, saltHiF, k0, k1, k2, k3);

    uint tx = (uint)clamp(floor(uv01.x * 16.0), 0.0, 15.0);
    uint ty = (uint)clamp(floor(uv01.y * 16.0), 0.0, 15.0);
    uint origIdx = (ty << 4) | tx;
    uint dstIdx = OasFeistel8(origIdx, k0, k1, k2, k3);

    float2 localUv = frac(uv01 * 16.0);
    float2 halfPx = 0.5 * texelSize.xy * 16.0;
    localUv = clamp(localUv, halfPx, 1.0 - halfPx);

    outPerm = (k0 ^ k1 ^ (origIdx * 73u)) % 6u;
    return (float2((float)(dstIdx & 15u), (float)(dstIdx >> 4)) + localUv) * (1.0 / 16.0);
}

inline fixed4 OasSampleEncryptedTex2D(
    sampler2D tex,
    float4 texelSize,
    float2 uv,
    float texEncrypted,
    float key0,
    float key1,
    float key2,
    float key3,
    float key4,
    float key5,
    float key6,
    float key7,
    float saltLoF,
    float saltHiF)
{
    if (texEncrypted < 0.5)
    {
        return tex2D(tex, uv);
    }

    float2 dx = ddx(uv);
    float2 dy = ddy(uv);
    uint cPerm = 0u;
    float2 dstUv = OasOscComputeFeistelUv(
        uv, texelSize,
        key0, key1, key2, key3, key4, key5, key6, key7,
        saltLoF, saltHiF,
        cPerm);

    fixed4 enc = tex2Dgrad(tex, dstUv, dx, dy);
    return fixed4(OasUnpermuteRgb(enc.rgb, cPerm), enc.a);
}

#endif // OPEN_AVATAR_SHIELD_TEX_INCLUDED
