#ifndef OPEN_AVATAR_SHIELD_INCLUDED
#define OPEN_AVATAR_SHIELD_INCLUDED

// ============================================================================
// OpenAvatarShield (MIT License)
// Reusable zero-CRT, TBN local-space vertex decryption header for Unity Built-in RP
//
// Define OAS_SKIP_UNIFORM_DECLARATIONS before including this file when your
// shader framework (such as lilToon's LIL_CUSTOM_PROPERTIES / LIL_CUSTOM_TEXTURES)
// declares the uniforms inside its own UnityPerMaterial CBUFFER, and call
// OasDecryptVertexWithParams(...) directly.
// ============================================================================

inline float OasWrap256(float v)
{
    return v - (v >= 256.0 ? 256.0 : 0.0);
}

inline void OasDecryptVertexWithParams(
    inout float3 positionOS,
    float3 normalOS,
    float4 tangentOS,
    float4 oasMeta,
    sampler2D permLut,
    float oasKey,
    float ampScale)
{
    // oasMeta = float4(s1, amp, s2, active)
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

    float k = clamp(floor(oasKey + 0.5), 0.0, 255.0);
    float idx1 = OasWrap256(oasMeta.x + k);
    float idx2 = OasWrap256(oasMeta.z + (255.0 - k));

    float3 d1 = tex2Dlod(permLut, float4((idx1 + 0.5) * (1.0 / 256.0), 0.5, 0.0, 0.0)).xyz;
    float3 d2 = tex2Dlod(permLut, float4((idx2 + 0.5) * (1.0 / 256.0), 0.5, 0.0, 0.0)).xyz;

    float3 delta = ((d1 + d2) * 0.5) * (oasMeta.y * ampScale);
    positionOS -= (delta.x * N + delta.y * T + delta.z * B);
}

#ifndef OAS_SKIP_UNIFORM_DECLARATIONS

sampler2D _OasPermLUT;
float _OasKey;
float _OasAmplitudeScale;

inline void OasDecryptVertex(
    inout float3 positionOS,
    float3 normalOS,
    float4 tangentOS,
    float4 oasMeta)
{
    OasDecryptVertexWithParams(
        positionOS,
        normalOS,
        tangentOS,
        oasMeta,
        _OasPermLUT,
        _OasKey,
        _OasAmplitudeScale);
}

#define OAS_DECRYPT_VERTEX(pos, nrm, tan, uvMeta) \
    OasDecryptVertex((pos).xyz, (nrm).xyz, (tan), (uvMeta))

#endif // OAS_SKIP_UNIFORM_DECLARATIONS

#endif // OPEN_AVATAR_SHIELD_INCLUDED
