#ifndef OPEN_AVATAR_SHIELD_TEX_INCLUDED
#define OPEN_AVATAR_SHIELD_TEX_INCLUDED

#include "OpenAvatarShieldOsc.hlsl"

// ============================================================================
// OpenAvatarShield v0.3 (MIT License) — Zero-CRT 16x16 Feistel Texture Decryptor
// Uses a 4-round 8-bit balanced Feistel bijection on tile indices [0..255] +
// per-tile 6-way RGB channel permutation + tex2Dgrad half-texel clamped fetch.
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
    if (p == 1u) return c.rbg;
    if (p == 2u) return c.grb;
    if (p == 3u) return c.brg;
    if (p == 4u) return c.gbr;
    if (p == 5u) return c.bgr;
    return c.rgb;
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
    float2 uv01 = frac(uv);

    uint l0 = (uint)clamp(floor(key0 + 0.5), 0.0, 127.0);
    uint l1 = (uint)clamp(floor(key1 + 0.5), 0.0, 127.0);
    uint l2 = (uint)clamp(floor(key2 + 0.5), 0.0, 127.0);
    uint l3 = (uint)clamp(floor(key3 + 0.5), 0.0, 127.0);
    uint l4 = (uint)clamp(floor(key4 + 0.5), 0.0, 127.0);
    uint l5 = (uint)clamp(floor(key5 + 0.5), 0.0, 127.0);
    uint l6 = (uint)clamp(floor(key6 + 0.5), 0.0, 127.0);
    uint l7 = (uint)clamp(floor(key7 + 0.5), 0.0, 127.0);

    uint kLo = l0 | (l1 << 7) | (l2 << 14) | (l3 << 21);
    uint kHi = l4 | (l5 << 7) | (l6 << 14) | (l7 << 21);
    uint saltLo = (uint)clamp(floor(saltLoF + 0.5), 0.0, 16777215.0);
    uint saltHi = (uint)clamp(floor(saltHiF + 0.5), 0.0, 16777215.0);

    uint k0 = kLo ^ (saltLo << 4);
    uint k1 = kHi ^ (saltHi << 4);
    uint k2 = ((kLo << 13) | (kHi >> 15)) ^ 0xA5A5F00Du ^ saltHi;
    uint k3 = ((kHi << 11) | (kLo >> 17)) ^ 0x5A5A1337u ^ saltLo;

    uint tx = (uint)clamp(floor(uv01.x * 16.0), 0.0, 15.0);
    uint ty = (uint)clamp(floor(uv01.y * 16.0), 0.0, 15.0);
    uint origIdx = (ty << 4) | tx;
    uint dstIdx = OasFeistel8(origIdx, k0, k1, k2, k3);

    float2 localUv = frac(uv01 * 16.0);
    float2 halfPx = 0.5 * texelSize.xy * 16.0;
    localUv = clamp(localUv, halfPx, 1.0 - halfPx);

    float2 dstUv = (float2((float)(dstIdx & 15u), (float)(dstIdx >> 4)) + localUv) * (1.0 / 16.0);
    fixed4 enc = tex2Dgrad(tex, dstUv, dx, dy);

    uint cPerm = (k0 ^ k1 ^ (origIdx * 73u)) % 6u;
    return fixed4(OasUnpermuteRgb(enc.rgb, cPerm), enc.a);
}

#endif // OPEN_AVATAR_SHIELD_TEX_INCLUDED
