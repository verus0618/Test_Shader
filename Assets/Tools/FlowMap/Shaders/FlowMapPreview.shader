// Preview of a baked flow map: animates a pattern along the flow, or shows the raw channels.
Shader "VFX/FlowMap Preview"
{
    Properties
    {
        [NoScaleOffset] _FlowMap ("Flow Map", 2D) = "gray" {}
        [Enum(Animated Pattern, 0, Flow Color, 1, Blue Channel, 2, Alpha Channel, 3, Arrows Grid, 4)] _ViewMode ("View Mode", Float) = 0
        _PatternTex ("Pattern Texture (optional)", 2D) = "white" {}
        [Toggle] _ProceduralPattern ("Procedural Checker", Float) = 1
        _PatternTiling ("Pattern Tiling", Float) = 10
        _FlowStrength ("Flow Strength", Float) = 0.15
        _FlowSpeed ("Cycles Per Second", Float) = 0.5
        _FlowInvert ("Flow Invert (set by baker)", Vector) = (1, 1, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "FlowMapPreview"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "FlowMap.hlsl"

            // Matches the Enum attribute on _ViewMode.
            #define VIEW_ANIMATED 0
            #define VIEW_FLOW_COLOR 1
            #define VIEW_BLUE 2
            #define VIEW_ALPHA 3
            #define VIEW_ARROWS 4

            TEXTURE2D(_FlowMap);
            SAMPLER(sampler_FlowMap);
            TEXTURE2D(_PatternTex);
            SAMPLER(sampler_PatternTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _PatternTex_ST;
                float4 _FlowInvert;
                float _ViewMode;
                float _ProceduralPattern;
                float _PatternTiling;
                float _FlowStrength;
                float _FlowSpeed;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            float3 SamplePattern(float2 uv)
            {
                if (_ProceduralPattern > 0.5)
                {
                    float2 cell = floor(uv);
                    float checker = fmod(abs(cell.x + cell.y), 2.0);
                    float2 local = frac(uv);
                    // Thin lines inside each cell make the motion easy to read.
                    float gridLine = step(0.9, local.x) + step(0.9, local.y);
                    return lerp(float3(0.15, 0.18, 0.22), float3(0.55, 0.6, 0.65), checker) + saturate(gridLine) * 0.25;
                }

                return SAMPLE_TEXTURE2D(_PatternTex, sampler_PatternTex, uv * _PatternTex_ST.xy + _PatternTex_ST.zw).rgb;
            }

            // Arrow-shaped mask per grid cell, pointing along the flow.
            float ArrowsGrid(float2 uv, float2 flow)
            {
                const float cells = 24.0;
                float2 cellUV = frac(uv * cells) - 0.5;
                float lengthFlow = length(flow);
                if (lengthFlow < 1e-4)
                    return 0.0;

                float2 forward = flow / lengthFlow;
                float2 side = float2(-forward.y, forward.x);
                float along = dot(cellUV, forward);
                float across = abs(dot(cellUV, side));
                float halfLength = 0.4 * saturate(lengthFlow);
                float shaft = step(abs(along), halfLength) * step(across, 0.04);
                float head = step(halfLength - 0.2, along) * step(along, halfLength) * step(across, (halfLength - along) * 0.6);
                return saturate(shaft + head);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float4 encoded = SAMPLE_TEXTURE2D(_FlowMap, sampler_FlowMap, input.uv);
                float2 flow;
                FlowMapDecode_float(encoded.rg, _FlowInvert.xy, flow);

                int mode = (int)_ViewMode;
                if (mode == VIEW_FLOW_COLOR)
                    return half4(flow * 0.5 + 0.5, 0.0, 1.0);
                if (mode == VIEW_BLUE)
                    return half4(encoded.bbb, 1.0);
                if (mode == VIEW_ALPHA)
                    return half4(encoded.aaa, 1.0);

                float2 patternUV = input.uv * _PatternTiling;
                float2 uvA;
                float2 uvB;
                float blend;
                // Flow is in UV units per cycle relative to the full surface, so scale it by the tiling.
                FlowMapUV_float(patternUV, flow * _PatternTiling, _Time.y * _FlowSpeed, _FlowStrength, 0.0, uvA, uvB, blend);
                float3 color = lerp(SamplePattern(uvA), SamplePattern(uvB), blend);

                if (mode == VIEW_ARROWS)
                {
                    float arrows = ArrowsGrid(input.uv, flow);
                    color = lerp(float3(flow * 0.5 + 0.5, 0.0) * 0.6, float3(1.0, 1.0, 1.0), arrows);
                }

                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
