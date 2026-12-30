Shader "Hidden/LostTemple/RainRippleNormalGen"
{
    Properties
    {
        _RippleTime ("Ripple Time", Float) = 0.0
        _RippleStrength ("Ripple Strength", Float) = 1.0
        _WindOffset ("Wind Offset", Vector) = (0.0, 0.0, 0.0, 0.0)
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="HDRenderPipeline" }
        Pass
        {
            Name "RainRippleNormalGen"
            ZTest Always
            Cull Off
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "UnityCG.cginc"

            float _RippleTime;
            float _RippleStrength;
            float4 _WindOffset;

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

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = UnityObjectToClipPos(v.positionOS);
                o.uv = v.uv;
                return o;
            }

            float2 Hash22(float2 p)
            {
                p = float2(dot(p, float2(127.1, 311.7)), dot(p, float2(269.5, 183.3)));
                return frac(sin(p) * 43758.5453123);
            }

            float Hash12(float2 p)
            {
                float h = dot(p, float2(127.1, 311.7));
                return frac(sin(h) * 43758.5453123);
            }

            // Tile-seamless cell modulo for integer grid scale
            float2 WrapCell(float2 cell, float gridScale)
            {
                return fmod(fmod(cell, gridScale) + gridScale, gridScale);
            }

            // One seamless layer of expanding physical concentric raindrop wave slopes
            float2 ComputeRippleLayer(float2 uv, float gridScale, float speed, float timeOffset, float freq, float falloff)
            {
                float2 gv = uv * gridScale;
                float2 baseCell = floor(gv);
                float2 localUV = frac(gv);

                float2 slope = float2(0.0, 0.0);

                [unroll]
                for (int oy = -1; oy <= 1; oy++)
                {
                    [unroll]
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        float2 offset = float2((float)ox, (float)oy);
                        float2 cellID = WrapCell(baseCell + offset, gridScale);

                        float2 rnd = Hash22(cellID + timeOffset * 3.17);
                        float cycleSpeed = speed * lerp(0.78, 1.24, rnd.x);
                        float rawT = _RippleTime * cycleSpeed + rnd.y * 11.73 + timeOffset;
                        float phase = frac(rawT);
                        float dropIndex = floor(rawT);

                        // Shift drop center slightly inside its cell each cycle so impacts never repeat in one spot
                        float2 dropRnd = Hash22(cellID * 1.37 + dropIndex * 19.31 + timeOffset);
                        float2 dropCenter = offset + lerp(0.18, 0.82, dropRnd);

                        float2 delta = localUV - dropCenter;
                        float dist = length(delta);

                        // Expanding wave front radius with soft birth & exponential lifetime attenuation
                        float maxRadius = lerp(0.42, 0.68, Hash12(cellID + dropIndex * 7.13));
                        float front = phase * maxRadius;
                        float ringDist = dist - front;

                        // Only evaluate active wave packet band around the expanding front
                        float band = exp(-ringDist * ringDist * falloff);
                        // Multi-crest concentric capillary ripple damped behind the leading wave front
                        float trailingMask = smoothstep(-0.32, 0.02, ringDist) * smoothstep(0.10, 0.0, ringDist);
                        float waveSlope = cos(ringDist * freq) * band * lerp(0.35, 1.0, trailingMask);

                        float fadeIn = smoothstep(0.0, 0.07, phase);
                        float fadeOut = pow(saturate(1.0 - phase), 1.65);
                        float env = fadeIn * fadeOut * smoothstep(0.0, 0.025, dist);

                        float2 dir = delta / max(dist, 0.001);
                        slope += dir * (waveSlope * env);
                    }
                }

                return slope;
            }

            // Seamless low-amplitude wind capillary water shimmer
            float2 ComputeWindMicroSlope(float2 uv)
            {
                float t = _RippleTime;
                float2 p = uv * 6.2831853; // exact integer harmonic cycles over [0..1] for seamless tiling
                float w1 = cos(p.x * 3.0 + p.y * 2.0 + t * 2.1 + _WindOffset.x * 6.2831853);
                float w2 = cos(p.x * -2.0 + p.y * 4.0 - t * 1.7 + _WindOffset.y * 6.2831853);
                float w3 = sin(p.x * 5.0 - p.y * 3.0 + t * 2.9);
                return float2(w1 * 0.035 - w2 * 0.025 + w3 * 0.020,
                              w1 * 0.025 + w2 * 0.035 - w3 * 0.015);
            }

            float4 frag(Varyings i) : SV_Target
            {
                float2 slope = float2(0.0, 0.0);
                // 3 overlapping seamless scales mimic realistic heavy storm puddle impacts
                slope += ComputeRippleLayer(i.uv, 5.0,  0.95, 0.00, 42.0, 140.0) * 0.42;
                slope += ComputeRippleLayer(i.uv, 8.0,  1.22, 3.19, 54.0, 210.0) * 0.34;
                slope += ComputeRippleLayer(i.uv, 12.0, 1.55, 7.41, 68.0, 320.0) * 0.24;
                slope += ComputeWindMicroSlope(i.uv);

                slope *= _RippleStrength;
                float3 n = normalize(float3(-slope.x, -slope.y, 1.0));

                // Pack compatible with both UnpackNormalmapRGorAG (w,y) and UnpackNormalRGB (r,g,b)
                float nx = saturate(n.x * 0.5 + 0.5);
                float ny = saturate(n.y * 0.5 + 0.5);
                float nz = saturate(n.z * 0.5 + 0.5);
                return float4(nx, ny, nz, nx);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
