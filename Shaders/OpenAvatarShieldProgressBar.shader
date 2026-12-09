Shader "OpenAvatarShield/ProgressBar"
{
    Properties
    {
        _OasProgress ("Unlock Progress", Range(0, 1)) = 0.0
        _BgColor ("Background Color", Color) = (0.06, 0.09, 0.16, 0.90)
        _BorderColor ("Border Color", Color) = (0.28, 0.42, 0.62, 1.0)
        _LockedColor ("Locked Accent Color", Color) = (0.94, 0.27, 0.27, 1.0)
        _FillColor ("Loading Fill Color", Color) = (0.22, 0.74, 0.97, 1.0)
        _CompleteColor ("Unlocked Color", Color) = (0.06, 0.73, 0.51, 1.0)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }
        LOD 100
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _OasProgress;
            fixed4 _BgColor;
            fixed4 _BorderColor;
            fixed4 _LockedColor;
            fixed4 _FillColor;
            fixed4 _CompleteColor;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv     : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv  : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                float prog = saturate(_OasProgress);

                float borderX = step(uv.x, 0.025) + step(0.975, uv.x);
                float borderY = step(uv.y, 0.12) + step(0.88, uv.y);
                float isBorder = saturate(borderX + borderY);

                float innerX = saturate((uv.x - 0.03) / 0.94);
                float isInner = step(0.03, uv.x) * step(uv.x, 0.97) * step(0.15, uv.y) * step(uv.y, 0.85);

                fixed4 col = _BgColor;
                if (prog < 0.01)
                {
                    // Subtle pulsing locked bar
                    float pulse = 0.55 + 0.45 * sin(_Time.y * 4.0);
                    float stripe = step(0.5, frac(uv.x * 8.0 - _Time.y * 0.5));
                    col.rgb = lerp(col.rgb, _LockedColor.rgb * pulse, isInner * stripe * 0.35);
                }
                else
                {
                    float filled = step(innerX, prog) * isInner;
                    float shimmer = 0.85 + 0.15 * sin(uv.x * 24.0 - _Time.y * 6.0);
                    fixed3 barRgb = lerp(_FillColor.rgb, _CompleteColor.rgb, smoothstep(0.85, 1.0, prog)) * shimmer;
                    col.rgb = lerp(col.rgb, barRgb, filled);
                    col.a = lerp(col.a, 0.98, filled);
                }

                fixed3 borderRgb = lerp(_BorderColor.rgb, _CompleteColor.rgb, smoothstep(0.9, 1.0, prog));
                col.rgb = lerp(col.rgb, borderRgb, isBorder);
                col.a = lerp(col.a, 1.0, isBorder);
                return col;
            }
            ENDCG
        }
    }
}
