Shader "Custom/UI/WarningEye"
{
    Properties
    {
        _EyeColor ("Eye Red", Color) = (1, 0.13, 0.18, 1)
        _GlowColor ("Glow Red", Color) = (1, 0.04, 0.08, 1)
        _Open ("Eye Open (0-1)", Range(0,1)) = 0
        _LineWidth ("Line Width", Range(0.01,0.15)) = 0.055
        _GlowWidth ("Glow Width", Range(0.03,0.40)) = 0.22
        _GlowStrength ("Glow Strength", Range(0,1)) = 0.55
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _EyeColor;
                float4 _GlowColor;
                float _Open;
                float _LineWidth;
                float _GlowWidth;
                float _GlowStrength;
            CBUFFER_END

            Varyings Vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 p = (i.uv - 0.5) * 2.0;
                float x = p.x / 0.90;
                float y = p.y;
                float xAbs = abs(x);
                float xMask = 1.0 - smoothstep(0.95, 1.0, xAbs);
                float curve = sqrt(max(0.0, 1.0 - x*x));
                float halfHeight = 0.70 * saturate(_Open) * curve;
                float distToLid = abs(abs(y) - halfHeight);

                float lid = (1.0 - smoothstep(_LineWidth, _LineWidth + 0.025, distToLid)) * xMask;
                float inside = (1.0 - smoothstep(max(0.0, halfHeight - 0.045), halfHeight + 0.005, abs(y))) * xMask;
                float irisVisibility = smoothstep(0.12, 0.33, _Open);
                float radial = length(float2(x, y));
                float iris = (1.0 - smoothstep(0.29, 0.32, radial)) * inside * irisVisibility;
                float pupil = (1.0 - smoothstep(0.12, 0.15, radial)) * iris;

                float glow = (1.0 - smoothstep(_LineWidth, _LineWidth + _GlowWidth, distToLid))
                             * xMask * saturate(_GlowStrength);
                float alpha = saturate(max(max(lid, iris), max(inside * 0.16, glow * 0.45)));
                float3 rgb = lerp(_GlowColor.rgb, _EyeColor.rgb, saturate(max(lid, iris)));
                rgb = lerp(rgb, float3(0.16, 0.015, 0.025), pupil);
                return half4(rgb * i.color.rgb, alpha * _EyeColor.a * i.color.a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
