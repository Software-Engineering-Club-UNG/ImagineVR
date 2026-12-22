// A generated picture hung on a face of a plain shape: Unlit with one texture sample, lit by the
// world's lights per vertex and fogged. Until the picture arrives (_Fade 0) it shows a soft moving
// wash, so the face reads as "being painted" and not as missing.
Shader "ImagineVR/Picture"
{
    Properties
    {
        _MainTex ("Picture", 2D) = "black" {}
        _Fade ("Arrived", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ImagineCommon.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float _Fade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 light : TEXCOORD1;   // rgb: light on the face, a: fog amount
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 ws = TransformObjectToWorld(v.positionOS.xyz);
                float3 nws = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(ws);
                o.uv = v.uv;
                // never quite black: a picture should still be made out at night
                half3 light = max(ImInteriorLight(half3(1.0, 1.0, 1.0), nws, ws), half3(0.22, 0.22, 0.22));
                o.light = half4(light, ImFog(ws, _WorldSpaceCameraPos));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv;
                half3 wash = lerp(half3(0.16, 0.15, 0.24), half3(0.55, 0.40, 0.36), saturate(uv.y * 0.8 + 0.2 * sin(uv.x * 4.0 + _Time.y * 0.7)));
                float sweep = frac((uv.x + uv.y) * 0.5 - _Time.y * 0.35);
                wash += 0.16 * smoothstep(0.18, 0.0, abs(sweep - 0.5));
                half3 picture = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb;
                half3 col = lerp(wash, picture, _Fade) * i.light.rgb;
                return half4(lerp(col, _ImFogColor.rgb, i.light.a), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
