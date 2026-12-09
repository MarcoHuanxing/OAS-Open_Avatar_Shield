#ifndef OPEN_AVATAR_SHIELD_INCLUDED
#define OPEN_AVATAR_SHIELD_INCLUDED

// ============================================================================
// OpenAvatarShield (MIT License)
// Reusable zero-CRT, TBN local-space vertex decryption header for Unity Built-in RP
//
// Add these 3 properties to your Shader's Properties {} block:
//   [NoScaleOffset] _OasPermLUT ("OAS Permutation LUT", 2D) = "black" {}
//   _OasKey ("OAS 8-bit Key", Range(0, 255)) = 0
//   _OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0
//
// Include this file and call in ForwardBase, ForwardAdd, and ShadowCaster:
//   #include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"
//   OAS_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
// ============================================================================

sampler2D _OasPermLUT;
float _OasKey;
float _OasAmplitudeScale;

inline float OasWrap256(float v)
{
    return v - (v >= 256.0 ? 256.0 : 0.0);
}

inline void OasDecryptVertex(
    inout float3 positionOS,
    float3 normalOS,
    float4 tangentOS,
    float4 oasMeta)
{
    // oasMeta = float4(s1, amp, s2, active) stored in UV3 (configurable)
    // Skip cleanly for unscrambled meshes (active < 0.5) or zero-amplitude vertices
    if (oasMeta.w < 0.5 || oasMeta.y <= 1e-6 || _OasAmplitudeScale <= 1e-6)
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

    float k = clamp(floor(_OasKey + 0.5), 0.0, 255.0);
    float idx1 = OasWrap256(oasMeta.x + k);
    float idx2 = OasWrap256(oasMeta.z + (255.0 - k));

    float3 d1 = tex2Dlod(_OasPermLUT, float4((idx1 + 0.5) * (1.0 / 256.0), 0.5, 0.0, 0.0)).xyz;
    float3 d2 = tex2Dlod(_OasPermLUT, float4((idx2 + 0.5) * (1.0 / 256.0), 0.5, 0.0, 0.0)).xyz;

    float3 delta = ((d1 + d2) * 0.5) * (oasMeta.y * _OasAmplitudeScale);
    positionOS -= (delta.x * N + delta.y * T + delta.z * B);
}

#define OAS_DECRYPT_VERTEX(pos, nrm, tan, uvMeta) \
    OasDecryptVertex((pos).xyz, (nrm).xyz, (tan), (uvMeta))

#endif // OPEN_AVATAR_SHIELD_INCLUDED
