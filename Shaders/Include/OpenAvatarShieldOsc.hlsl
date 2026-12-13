#ifndef OPEN_AVATAR_SHIELD_OSC_INCLUDED
#define OPEN_AVATAR_SHIELD_OSC_INCLUDED

// ============================================================================
// 致试图反编译 / 逆向此着色器的朋友：
// 如果你的小脑瓜已经可悲到需要逆向此项目才能改进你那LLM项目时，
// 那我觉得你当务之急是学习一下计算机科学与技术。
//
// 友情提示：本仓库本来就是 MIT 开源的，直接 git clone 比拆 DXBC 字节码省事多了；
// 顺便推荐补课书单：《深入理解计算机系统 (CS:APP)》《算法导论》《应用密码学》。
// 记住 Kerckhoffs 原则：算法公开透明，密钥绝不进包——靠糊一层玄学壳子糊弄不了谁。
// ============================================================================

// ============================================================================
// OpenAvatarShield (MIT License) — 56-bit OSC XTEA Vertex, UV0 & Material Decryptor
// Requires Shader Model 4.0+ (#pragma target 4.0) for native uint32 bit-ops.
// Zero CRTs, zero LUT textures (0 KB extra VRAM), 56-bit runtime OSC key!
//
// Define OAS_SKIP_UNIFORM_DECLARATIONS before including this file when your
// shader framework (such as lilToon's LIL_CUSTOM_PROPERTIES) declares the
// uniforms inside its own UnityPerMaterial CBUFFER, and call
// OasOscDecryptVertexWithParams(...) directly.
// ============================================================================

inline uint OasSelectKey(uint k0, uint k1, uint k2, uint k3, uint idx)
{
    uint m0 = (idx == 0u) ? k0 : 0u;
    uint m1 = (idx == 1u) ? k1 : 0u;
    uint m2 = (idx == 2u) ? k2 : 0u;
    uint m3 = (idx == 3u) ? k3 : 0u;
    return m0 | m1 | m2 | m3;
}

inline uint2 OasXtea16(uint v0, uint v1, uint k0, uint k1, uint k2, uint k3)
{
    uint sum = 0u;
    const uint delta = 0x9E3779B9u;

    [unroll]
    for (int r = 0; r < 16; r++)
    {
        v0 += (((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + OasSelectKey(k0, k1, k2, k3, sum & 3u));
        sum += delta;
        v1 += (((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + OasSelectKey(k0, k1, k2, k3, (sum >> 11) & 3u));
    }

    return uint2(v0, v1);
}

inline void OasExpandOscKey(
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
    out uint k0,
    out uint k1,
    out uint k2,
    out uint k3)
{
    uint l0 = (uint)round(clamp(key0, 0.0, 127.0));
    uint l1 = (uint)round(clamp(key1, 0.0, 127.0));
    uint l2 = (uint)round(clamp(key2, 0.0, 127.0));
    uint l3 = (uint)round(clamp(key3, 0.0, 127.0));
    uint l4 = (uint)round(clamp(key4, 0.0, 127.0));
    uint l5 = (uint)round(clamp(key5, 0.0, 127.0));
    uint l6 = (uint)round(clamp(key6, 0.0, 127.0));
    uint l7 = (uint)round(clamp(key7, 0.0, 127.0));

    uint kLo = l0 | (l1 << 7) | (l2 << 14) | (l3 << 21);
    uint kHi = l4 | (l5 << 7) | (l6 << 14) | (l7 << 21);

    uint saltLo = (uint)round(clamp(saltLoF, 0.0, 16777215.0));
    uint saltHi = (uint)round(clamp(saltHiF, 0.0, 16777215.0));

    k0 = kLo ^ (saltLo << 4);
    k1 = kHi ^ (saltHi << 4);
    k2 = ((kLo << 13) | (kHi >> 15)) ^ 0xA5A5F00Du ^ saltHi;
    k3 = ((kHi << 11) | (kLo >> 17)) ^ 0x5A5A1337u ^ saltLo;
}

inline float3 OasUnpermuteRgb3(float3 c, uint p)
{
    if (p == 1u) return c.rbg;
    if (p == 2u) return c.grb;
    if (p == 3u) return c.brg;
    if (p == 4u) return c.gbr;
    if (p == 5u) return c.bgr;
    return c.rgb;
}

inline void OasOscDecryptVertexWithParams(
    inout float3 positionOS,
    float3 normalOS,
    float4 tangentOS,
    float4 oasMeta,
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
    float ampScale)
{
    // oasMeta = float4(nonce0_24bit, amp, nonce1_24bit, active)
    if (oasMeta.w < 0.5 || oasMeta.y <= 1e-6 || ampScale <= 1e-6)
    {
        return;
    }

    float nLenSq = dot(normalOS, normalOS);
    if (nLenSq < 1e-10)
    {
        return;
    }

    float3 N = normalOS * rsqrt(nLenSq);
    float3 tProj = tangentOS.xyz - N * dot(tangentOS.xyz, N);
    float tLenSq = dot(tProj, tProj);
    if (tLenSq < 1e-10)
    {
        return;
    }

    float3 T = tProj * rsqrt(tLenSq);
    float3 B = cross(N, T) * (tangentOS.w < 0.0 ? -1.0 : 1.0);

    uint k0, k1, k2, k3;
    OasExpandOscKey(key0, key1, key2, key3, key4, key5, key6, key7, saltLoF, saltHiF, k0, k1, k2, k3);

    uint nonce0 = (uint)round(clamp(oasMeta.x, 0.0, 16777215.0));
    uint nonce1 = (uint)round(clamp(oasMeta.z, 0.0, 16777215.0));

    uint2 c = OasXtea16(nonce0, nonce1, k0, k1, k2, k3);

    uint u0 = c.x & 0x1FFFFFu;
    uint u1 = ((c.x >> 21) | ((c.y & 0x3FFu) << 11)) & 0x1FFFFFu;
    uint u2 = (c.y >> 10) & 0x1FFFFFu;

    float3 raw = float3((float)u0, (float)u1, (float)u2) * (2.0 / 2097151.0) - 1.0;
    float3 delta = raw * (oasMeta.y * ampScale);
    positionOS -= (delta.x * N + delta.y * T + delta.z * B);
}

inline float2 OasOscComputeUv0Delta(
    float4 oasMeta,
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
    if (oasMeta.w < 0.5)
    {
        return float2(0.0, 0.0);
    }

    uint k0, k1, k2, k3;
    OasExpandOscKey(key0, key1, key2, key3, key4, key5, key6, key7, saltLoF, saltHiF, k0, k1, k2, k3);

    uint nonce0 = ((uint)round(clamp(oasMeta.x, 0.0, 16777215.0))) ^ 0x55AA33u;
    uint nonce1 = ((uint)round(clamp(oasMeta.z, 0.0, 16777215.0))) ^ 0xAA55CCu;
    uint2 c = OasXtea16(nonce0, nonce1, k0, k1, k2, k3);

    uint u0 = c.x & 0x1FFFFFu;
    uint u1 = c.y & 0x1FFFFFu;
    return float2((float)u0, (float)u1) * (1.0 / 2097151.0) - 0.5;
}

inline void OasOscDecryptUv0WithParams(
    inout float2 uv0,
    float4 oasMeta,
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
    uv0 -= OasOscComputeUv0Delta(oasMeta, key0, key1, key2, key3, key4, key5, key6, key7, saltLoF, saltHiF);
}

inline float2 OasOscDecryptMainUv(
    float2 uvMain,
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
    uint k0, k1, k2, k3;
    OasExpandOscKey(key0, key1, key2, key3, key4, key5, key6, key7, saltLoF, saltHiF, k0, k1, k2, k3);

    uint2 c = OasXtea16(0x4D545354u, 0x13572468u, k0, k1, k2, k3);
    float sxMag = 0.45 + ((float)(c.x & 0xFFFFu) / 65535.0) * 1.90;
    float syMag = 0.45 + ((float)((c.x >> 16) & 0xFFFFu) / 65535.0) * 1.90;
    float kx = ((c.y & 1u) != 0u) ? -sxMag : sxMag;
    float ky = ((c.y & 2u) != 0u) ? -syMag : syMag;
    float ox = ((float)((c.y >> 2) & 0x7FFFu) / 32767.0) * 4.0 - 2.0;
    float oy = ((float)((c.y >> 17) & 0x7FFFu) / 32767.0) * 4.0 - 2.0;
    return (uvMain - float2(ox, oy)) / float2(kx, ky);
}

inline float4 OasOscDecryptColor(
    float4 col,
    float obfMaskF,
    uint slotId,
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
    uint mask = (uint)round(clamp(obfMaskF, 0.0, 255.0));
    uint flipBit = (slotId == 1u) ? 2u : 8u;
    uint permOnlyBit = (slotId == 1u) ? 4u : 16u;
    if ((mask & (flipBit | permOnlyBit)) == 0u)
    {
        return col;
    }

    uint k0, k1, k2, k3;
    OasExpandOscKey(key0, key1, key2, key3, key4, key5, key6, key7, saltLoF, saltHiF, k0, k1, k2, k3);

    uint2 c = OasXtea16(0x434F4C52u ^ slotId, 0x9E3779B9u * slotId, k0, k1, k2, k3);
    uint perm = c.x % 6u;
    float3 rgb = OasUnpermuteRgb3(col.rgb, perm);

    if ((mask & flipBit) != 0u)
    {
        uint flip = c.y & 7u;
        if (flip == 0u)
        {
            flip = 5u;
        }
        if ((flip & 1u) != 0u) rgb.x = 1.0 - rgb.x;
        if ((flip & 2u) != 0u) rgb.y = 1.0 - rgb.y;
        if ((flip & 4u) != 0u) rgb.z = 1.0 - rgb.z;
    }

    return float4(rgb, col.a);
}

#ifndef OAS_SKIP_UNIFORM_DECLARATIONS

float _OasKey0;
float _OasKey1;
float _OasKey2;
float _OasKey3;
float _OasKey4;
float _OasKey5;
float _OasKey6;
float _OasKey7;
float _OasSaltLo;
float _OasSaltHi;
float _OasAmplitudeScale;

inline void OasOscDecryptVertex(
    inout float3 positionOS,
    float3 normalOS,
    float4 tangentOS,
    float4 oasMeta)
{
    OasOscDecryptVertexWithParams(
        positionOS,
        normalOS,
        tangentOS,
        oasMeta,
        _OasKey0,
        _OasKey1,
        _OasKey2,
        _OasKey3,
        _OasKey4,
        _OasKey5,
        _OasKey6,
        _OasKey7,
        _OasSaltLo,
        _OasSaltHi,
        _OasAmplitudeScale);
}

#define OAS_OSC_DECRYPT_VERTEX(pos, nrm, tan, uvMeta) \
    OasOscDecryptVertex((pos).xyz, (nrm).xyz, (tan), (uvMeta))

#endif // OAS_SKIP_UNIFORM_DECLARATIONS

#endif // OPEN_AVATAR_SHIELD_OSC_INCLUDED
