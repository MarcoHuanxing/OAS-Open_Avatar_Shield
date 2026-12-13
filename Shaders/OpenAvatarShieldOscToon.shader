// ============================================================================
// 如果你的小脑瓜已经可悲到需要逆向此项目才能改进你那LLM项目时，
// 那我觉得你当务之急是学习一下计算机科学与技术。（MIT 开源项目，欢迎直接学习基础算法）
// ============================================================================
Shader "OpenAvatarShield/Toon (OSC XTEA)"
{
    Properties
    {
        [Header(Base)]
        _MainTex ("Albedo (RGB)", 2D) = "white" {}
        _Color ("Color", Color) = (1, 1, 1, 1)

        [Header(Toon Shading)]
        _ShadeColor ("Shade Color", Color) = (0.72, 0.68, 0.78, 1)
        _ShadeShift ("Shade Shift", Range(-1, 1)) = 0.0
        _ShadeToony ("Shade Softness", Range(0.001, 1)) = 0.08

        [Header(Rim and Emission)]
        _RimColor ("Rim Color", Color) = (1, 1, 1, 0.25)
        _RimPower ("Rim Power", Range(0.5, 16)) = 4.0
        _EmissionMap ("Emission Map", 2D) = "black" {}
        [HDR] _EmissionColor ("Emission Color", Color) = (0, 0, 0, 1)

        [Header(Rendering)]
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull Mode", Float) = 2

        [Header(OpenAvatarShield OSC XTEA 56bit)]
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
        _OasTexEncrypted ("OAS Texture Encrypted", Float) = 0
        _OasUvEncrypted ("OAS UV0 Encrypted", Float) = 0
        _OasMatObfuscated ("OAS Material Obfuscation Mask", Float) = 0
        [NoScaleOffset] _OasMainTex ("OAS Encrypted MainTex", 2D) = "white" {}
        [Enum(Off, 0, Diagnostics, 1)] _OasDebugMode ("OAS Debug Mode", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }
        LOD 200
        Cull [_Cull]

        // --------------------------------------------------------------------
        // Pass 1: ForwardBase
        // --------------------------------------------------------------------
        Pass
        {
            Name "FORWARD_BASE"
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog

            #include "UnityCG.cginc"
            #include "Lighting.cginc"
            #include "AutoLight.cginc"
            #include "Include/OpenAvatarShieldOsc.hlsl"
            #include "Include/OpenAvatarShieldTex.hlsl"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _MainTex_TexelSize;
            sampler2D _OasMainTex;
            float4 _OasMainTex_TexelSize;
            float _OasTexEncrypted;
            float _OasUvEncrypted;
            float _OasMatObfuscated;
            float _OasDebugMode;
            fixed4 _Color;

            fixed4 _ShadeColor;
            float _ShadeShift;
            float _ShadeToony;

            fixed4 _RimColor;
            float _RimPower;
            sampler2D _EmissionMap;
            float4 _EmissionMap_ST;
            half4 _EmissionColor;

            struct appdata
            {
                float4 vertex    : POSITION;
                float3 normal    : NORMAL;
                float4 tangent   : TANGENT;
                float2 uv        : TEXCOORD0;
                float4 texcoord3 : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos      : SV_POSITION;
                float2 uv       : TEXCOORD0;
                float3 worldN   : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float3 shAmb    : TEXCOORD3;
                SHADOW_COORDS(4)
                UNITY_FOG_COORDS(5)
                float4 oasMeta  : TEXCOORD6;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                OAS_OSC_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);
                o.oasMeta = v.texcoord3;

                float2 decUv = v.uv;
                if (_OasUvEncrypted > 0.5)
                {
                    OasOscDecryptUv0WithParams(
                        decUv, v.texcoord3,
                        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                        _OasSaltLo, _OasSaltHi);
                }

                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(decUv, _MainTex);
                if (fmod(floor(_OasMatObfuscated + 0.5), 2.0) >= 0.5)
                {
                    o.uv = OasOscDecryptMainUv(
                        o.uv,
                        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                        _OasSaltLo, _OasSaltHi);
                }
                o.worldN = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.shAmb = ShadeSH9(float4(o.worldN, 1.0));
                TRANSFER_SHADOW(o);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                if (_OasDebugMode > 0.5)
                {
                    float keySum = _OasKey0 + _OasKey1 + _OasKey2 + _OasKey3 + _OasKey4 + _OasKey5 + _OasKey6 + _OasKey7;
                    if (i.oasMeta.w < 0.5) return fixed4(1.0, 0.0, 1.0, 1.0);
                    if (i.oasMeta.y <= 1e-6) return fixed4(0.2, 0.6, 1.0, 1.0);
                    if (keySum < 0.5) return fixed4(1.0, 0.15, 0.15, 1.0);
                    return fixed4(0.15, 0.95, 0.35, 1.0);
                }

                float2 mainUv = i.uv;

                fixed4 texSample = (_OasTexEncrypted > 0.5)
                    ? OasSampleEncryptedTex2D(
                        _OasMainTex, _OasMainTex_TexelSize, mainUv, _OasTexEncrypted,
                        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                        _OasSaltLo, _OasSaltHi)
                    : tex2D(_MainTex, mainUv);
                fixed4 decColor = (fixed4)OasOscDecryptColor(
                    _Color, _OasMatObfuscated, 1u,
                    _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                    _OasSaltLo, _OasSaltHi);
                fixed4 albedo = texSample * decColor;
                float3 N = normalize(i.worldN);
                float3 L = normalize(UnityWorldSpaceLightDir(i.worldPos));
                float3 V = normalize(UnityWorldSpaceViewDir(i.worldPos));

                float atten = SHADOW_ATTENUATION(i);
                float ndotl = dot(N, L) * 0.5 + 0.5;
                float shadeRamp = smoothstep(0.5 - _ShadeToony + _ShadeShift, 0.5 + _ShadeToony + _ShadeShift, ndotl * atten);

                half3 litCol = lerp(_ShadeColor.rgb, half3(1.0, 1.0, 1.0), shadeRamp);
                half3 lightColor = _LightColor0.rgb + max(half3(0.0, 0.0, 0.0), i.shAmb);

                float rim = pow(1.0 - saturate(dot(N, V)), _RimPower) * _RimColor.a;
                half3 emission = tex2D(_EmissionMap, TRANSFORM_TEX(i.uv, _EmissionMap)).rgb * _EmissionColor.rgb;

                half3 finalRgb = albedo.rgb * litCol * lightColor + _RimColor.rgb * rim + emission;
                fixed4 col = fixed4(finalRgb, albedo.a);
                UNITY_APPLY_FOG(i.fogCoord, col);
                return col;
            }
            ENDCG
        }

        // --------------------------------------------------------------------
        // Pass 2: ForwardAdd
        // --------------------------------------------------------------------
        Pass
        {
            Name "FORWARD_ADD"
            Tags { "LightMode" = "ForwardAdd" }
            Blend One One
            ZWrite Off

            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdadd_fullshadows
            #pragma multi_compile_fog

            #include "UnityCG.cginc"
            #include "Lighting.cginc"
            #include "AutoLight.cginc"
            #include "Include/OpenAvatarShieldOsc.hlsl"
            #include "Include/OpenAvatarShieldTex.hlsl"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _MainTex_TexelSize;
            sampler2D _OasMainTex;
            float4 _OasMainTex_TexelSize;
            float _OasTexEncrypted;
            float _OasUvEncrypted;
            float _OasMatObfuscated;
            fixed4 _Color;
            float _ShadeShift;
            float _ShadeToony;

            struct appdata
            {
                float4 vertex    : POSITION;
                float3 normal    : NORMAL;
                float4 tangent   : TANGENT;
                float2 uv        : TEXCOORD0;
                float4 texcoord3 : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos      : SV_POSITION;
                float2 uv       : TEXCOORD0;
                float3 worldN   : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                LIGHTING_COORDS(3, 4)
                UNITY_FOG_COORDS(5)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                OAS_OSC_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);

                float2 decUv = v.uv;
                if (_OasUvEncrypted > 0.5)
                {
                    OasOscDecryptUv0WithParams(
                        decUv, v.texcoord3,
                        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                        _OasSaltLo, _OasSaltHi);
                }

                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(decUv, _MainTex);
                if (fmod(floor(_OasMatObfuscated + 0.5), 2.0) >= 0.5)
                {
                    o.uv = OasOscDecryptMainUv(
                        o.uv,
                        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                        _OasSaltLo, _OasSaltHi);
                }
                o.worldN = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                TRANSFER_VERTEX_TO_FRAGMENT(o);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 mainUv = i.uv;

                fixed4 texSample = (_OasTexEncrypted > 0.5)
                    ? OasSampleEncryptedTex2D(
                        _OasMainTex, _OasMainTex_TexelSize, mainUv, _OasTexEncrypted,
                        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                        _OasSaltLo, _OasSaltHi)
                    : tex2D(_MainTex, mainUv);
                fixed4 decColor = (fixed4)OasOscDecryptColor(
                    _Color, _OasMatObfuscated, 1u,
                    _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,
                    _OasSaltLo, _OasSaltHi);
                fixed4 albedo = texSample * decColor;
                float3 N = normalize(i.worldN);
                float3 L = normalize(UnityWorldSpaceLightDir(i.worldPos));
                float atten = LIGHT_ATTENUATION(i);
                float ndotl = saturate(dot(N, L));
                float ramp = smoothstep(0.0, max(_ShadeToony, 0.001), ndotl + _ShadeShift) * atten;

                fixed4 col = fixed4(albedo.rgb * _LightColor0.rgb * ramp, 0.0);
                UNITY_APPLY_FOG_COLOR(i.fogCoord, col, fixed4(0, 0, 0, 0));
                return col;
            }
            ENDCG
        }

        // --------------------------------------------------------------------
        // Pass 3: ShadowCaster
        // --------------------------------------------------------------------
        Pass
        {
            Name "SHADOW_CASTER"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_shadowcaster

            #include "UnityCG.cginc"
            #include "Include/OpenAvatarShieldOsc.hlsl"

            struct appdata_shadow
            {
                float4 vertex    : POSITION;
                float3 normal    : NORMAL;
                float4 tangent   : TANGENT;
                float4 texcoord3 : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f_shadow
            {
                V2F_SHADOW_CASTER;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f_shadow vertShadow(appdata_shadow v)
            {
                v2f_shadow o;
                UNITY_INITIALIZE_OUTPUT(v2f_shadow, o);
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                OAS_OSC_DECRYPT_VERTEX(v.vertex, v.normal, v.tangent, v.texcoord3);

                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o);
                return o;
            }

            fixed4 fragShadow(v2f_shadow i) : SV_Target
            {
                SHADOW_CASTER_FRAGMENT(i);
            }
            ENDCG
        }
    }
}
