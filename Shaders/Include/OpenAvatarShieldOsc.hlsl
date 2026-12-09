#ifndef OPEN_AVATAR_SHIELD_OSC_INCLUDED
#define OPEN_AVATAR_SHIELD_OSC_INCLUDED

// ============================================================================
// OpenAvatarShield v0.2 (MIT License) — Dual-Symmetric OSC XTEA Vertex Decryptor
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

    uint nonce0 = (uint)clamp(floor(oasMeta.x + 0.5), 0.0, 16777215.0);
    uint nonce1 = (uint)clamp(floor(oasMeta.z + 0.5), 0.0, 16777215.0);

    uint2 c = OasXtea16(nonce0, nonce1, k0, k1, k2, k3);

    uint u0 = c.x & 0x1FFFFFu;
    uint u1 = ((c.x >> 21) | ((c.y & 0x3FFu) << 11)) & 0x1FFFFFu;
    uint u2 = (c.y >> 10) & 0x1FFFFFu;

    float3 raw = float3((float)u0, (float)u1, (float)u2) * (2.0 / 2097151.0) - 1.0;
    float3 delta = raw * (oasMeta.y * ampScale);
    positionOS -= (delta.x * N + delta.y * T + delta.z * B);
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
