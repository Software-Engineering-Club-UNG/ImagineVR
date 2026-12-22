// Lit.shader for meshes on which something has a `finish` or a `pattern` (see Finishes.cs, which
// packs both into UV1.y as one whole number). Everything a vertex does is Lit's, line for line:
// growing in, walking, wind, motion, light, fog. What is added is per pixel: a highlight from the
// sun, a reflection of the sky (of the lamplight, indoors), and the pattern.
// Glass is opaque: it is drawn combined with everything round it, and looks like glass by reflecting.
Shader "ImagineVR/LitPlus"
{
    Properties
    {
        _Tint ("Tint", Color) = (1,1,1,1)
        _Appear ("Appear", Range(0,1)) = 1
        _Motion ("Motion (orbit, bob height, bob speed, spin)", Vector) = (0,0,0,0)
        _Sway ("Sway", Float) = 1
        _Gait ("Gait (phase, stride, leg height, four legs)", Vector) = (0,0,0,0)
        _Flex ("Flex (beat, wing lift, tail wave, sit)", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ IM_BAKED
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ImagineCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                float4 _Motion;
                float _Appear;
                float _Sway;
                float4 _Gait;
                float4 _Flex;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;   // x: sway, y: finish and pattern
            #ifdef IM_BAKED
                float4 pivot : TEXCOORD2; // xyz: the object's origin, w: which way it was turned (radians)
            #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            // Faces are flat and their three vertices share one finish, so all but the first few of
            // these are the same right across a triangle.
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 albedo : COLOR;         // a: fog amount
                float3 view : TEXCOORD0;      // towards the eye, not normalized
                float4 surface : TEXCOORD1;   // xy: pattern repeats, z: pattern number, w: 1 under the sky, 0 indoors
                half4 normal : TEXCOORD2;     // a: emission
                half4 light : TEXCOORD3;      // rgb: light falling on it, a: how much of a lit window it is
                half4 ink : TEXCOORD4;        // the pattern's colour
                half4 look : TEXCOORD5;       // highlight strength, highlight tightness, reflection face on, metal
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // The order is Finishes.Names.
            half4 Finish(uint finish)
            {
                if (finish == 2u) return half4(0.7, 24.0, 0.35, 1.0);    // metal
                if (finish == 3u) return half4(1.5, 90.0, 0.8, 1.0);     // chrome
                if (finish == 4u) return half4(1.2, 120.0, 0.15, 0.0);   // glass
                if (finish == 5u) return half4(0.9, 60.0, 0.06, 0.0);    // paint
                if (finish == 6u) return half4(0.7, 40.0, 0.05, 0.0);    // gloss
                if (finish == 7u) return half4(0.12, 10.0, 0.01, 0.0);   // wood
                if (finish == 8u) return half4(0.06, 6.0, 0.0, 0.0);     // rubber
                if (finish == 11u) return half4(0.12, 8.0, 0.01, 0.0);   // skin
                return half4(0.0, 1.0, 0.0, 0.0);                        // none, matte, cloth, stone, glow
            }

            // The pattern's colour when none was given, from the colour of what it is on.
            half3 OwnInk(uint pattern, half3 albedo)
            {
                if (pattern == 3u) return lerp(albedo, half3(0.45, 0.43, 0.4), 0.6);   // mortar
                if (pattern == 7u) return half3(0.03, 0.05, 0.08);                     // window glass
                half bright = dot(albedo, half3(0.3, 0.6, 0.1));
                return bright < 0.04 ? albedo + 0.1 : albedo * 0.4;
            }

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float4x4 m = GetObjectToWorldMatrix();
            #ifdef IM_BAKED
                float3 origin = v.pivot.xyz;
            #else
                float3 origin = float3(m._m03, m._m13, m._m23);
            #endif
                float h = ImHash(origin.xz);

                float stagger = saturate(length(origin.xz) / 100.0) * 0.75 + h * 0.25;
                float a = saturate(_Appear * 3.0 - stagger * 2.0);
                float grow = ImBackOut(a) * step(0.0001, a);

            #ifdef IM_BAKED
                float3 local = v.positionOS.xyz - origin;
            #else
                float3 local = v.positionOS.xyz;
            #endif

                // Where this is on the thing itself, in metres, square to it: a pattern stays put on
                // what moves, and is as fine on a big copy as on a small one.
                float3 spot = local;
                float3 facing = v.normalOS;
            #ifdef IM_BAKED
                ImRotateY(spot, -v.pivot.w);
                ImRotateY(facing, -v.pivot.w);
            #else
                spot *= float3(length(float3(m._m00, m._m10, m._m20)), length(float3(m._m01, m._m11, m._m21)), length(float3(m._m02, m._m12, m._m22)));
            #endif

                float legWeight = saturate(1.0 - local.y / max(_Gait.z, 0.001)) * step(0.0001, _Gait.y);
                float legSide = sign(local.x) * lerp(1.0, sign(local.z), _Gait.w);
                local.z += sin(_Gait.x) * legSide * _Gait.y * legWeight;
                local.y += saturate(cos(_Gait.x) * legSide) * _Gait.y * 0.4 * legWeight * legWeight;
                // Sitting folds the legs away; wings beat hardest at their tips; a tail swings most at its end.
                local.y -= _Flex.w * clamp(local.y, 0.0, _Gait.z);
                local.y += sin(_Flex.x) * _Flex.y * local.x * local.x;
                local.x += sin(_Flex.x + local.z * _Flex.z) * saturate(0.5 - local.z * _Flex.z / 3.0) * 0.25 / max(_Flex.z, 0.001) * step(0.0001, _Flex.z);

                float3 pos = local * grow;
                float3 nrm = v.normalOS;

                float spin = _Motion.w * (_Time.y + h * 10.0);
                ImRotateY(pos, spin);
                ImRotateY(nrm, spin);

            #ifdef IM_BAKED
                float3 ws = origin + pos;
                float3 nws = normalize(nrm);
            #else
                float3 ws = mul(m, float4(pos, 1.0)).xyz;
                float3 nws = normalize(mul((float3x3)m, nrm));
            #endif

                float sway = v.uv2.x * _Sway * _ImWind.z;
                float phase = _Time.y * 1.6 + origin.x * 0.35 + origin.z * 0.27;
                ws.xz += _ImWind.xy * ((sin(phase) * 0.6 + sin(phase * 2.3 + 1.7) * 0.25) * sway);

                ws.y += sin(_Time.y * _Motion.z + h * 6.2831) * _Motion.y;

                float orbit = _Motion.x * _Time.y * (0.6 + 0.8 * h);
                ImRotateY(ws, orbit);
                ImRotateY(nws, orbit);

                o.positionCS = TransformWorldToHClip(ws);

                half vary = 0.93 + 0.14 * ImHash(origin.zx + 3.1);
                half3 albedo = ImPaint(v.color, _Tint.rgb) * vary;
                half night = saturate(v.uv.y) * _ImNight;
                half emit = saturate(v.uv.x + night);
                half fog = ImFog(ws, _WorldSpaceCameraPos) * (1.0 - 0.8 * emit);

                // finish + 16 * (pattern + 16 * (step + 60 * ink)): see Finishes.cs
                uint code = (uint)(v.uv2.y + 0.5);
                uint finish = code & 15u;
                uint pattern = (code >> 4) & 15u;
                uint rest = code >> 8;
                uint inkCode = rest / 60u;
                float metres = 0.02 * pow(1000.0, float(rest % 60u) / 59.0);

                half3 ink = OwnInk(pattern, albedo);
                if (inkCode > 0u)
                {
                    // a colour that was asked for is that colour, whatever the thing is tinted
                    uint c = inkCode - 1u;
                    float3 s = float3(float(c & 7u), float((c >> 3) & 7u), float((c >> 6) & 7u)) / 7.0;
                #ifndef UNITY_COLORSPACE_GAMMA
                    s = s * (s * (s * 0.305306011 + 0.682171111) + 0.012522878);
                #endif
                    ink = s * vary;
                }

                // laid flat on whichever side of the thing this face is most nearly on
                float3 side = abs(facing);
                float2 flat2 = side.y > side.x && side.y > side.z ? spot.xz : side.x > side.z ? spot.zy : spot.xy;

                float open = 1.0;
                if (_ImRoomCount != 0)
                {
                    float3 inside = mul(_ImInteriorInverse, float4(ws, 1.0)).xyz;
                    if (all(abs(inside - _ImInteriorCenter.xyz) <= _ImInteriorHalf.xyz)) open = 0.0;
                }

                o.albedo = half4(albedo, fog);
                o.view = _WorldSpaceCameraPos - ws;
                o.surface = float4(flat2 / metres, float(pattern), open);
                o.normal = half4(nws, emit);
                o.light = half4(ImInteriorLight(half3(1.0, 1.0, 1.0), nws, ws), step(1.5, v.uv.y) * night);
                o.ink = half4(ink, 1.0);
                o.look = Finish(finish);
                return o;
            }

            // Every one of these is given how much of a repeat one pixel covers (w), and settles to
            // its own average before it is too fine to draw, so that nothing shimmers far away.

            // 1 on lines at whole numbers, each `thick` to either side.
            float Rule(float x, float thick, float w)
            {
                float d = abs(frac(x - 0.5) - 0.5);
                float drawn = 1.0 - smoothstep(thick - w, thick + w, d);
                return lerp(drawn, thick * 2.0, saturate(w * 3.0 - 0.5));
            }

            // 1 for half of every repeat, 0 for the other half.
            float Band(float x, float w)
            {
                float d = abs(frac(x) * 2.0 - 1.0);
                return lerp(smoothstep(0.5 - w, 0.5 + w, d), 0.5, saturate(w * 3.0 - 0.5));
            }

            // x: how much of the pattern's colour, y: how bright, z: how much a lit window. The order is Finishes.Patterns.
            float3 Pattern(int kind, float2 p, float2 w)
            {
                float one = max(w.x, w.y);
                float clear = 1.0 - saturate(one * 3.0 - 0.5);   // 0 once a repeat is too small to see
                float fine = 1.0 - saturate(one * 14.0 - 0.5);   // the same for the grain of wood
                if (kind == 1) return float3(Band(p.y, w.y), 1.0, 0.0);   // stripes
                if (kind == 2)   // checker
                {
                    float x = Band(p.x, w.x), y = Band(p.y, w.y);
                    return float3(x + y - 2.0 * x * y, 1.0, 0.0);
                }
                if (kind == 3)   // bricks: a repeat is one brick long, and three courses high
                {
                    float2 q = float2(p.x, p.y * 3.0);
                    q.x += frac(floor(q.y) * 0.5);
                    float mortar = max(Rule(q.x, 0.025, w.x), Rule(q.y, 0.07, w.y * 3.0));
                    return float3(mortar, 1.0 + (ImHash(floor(q)) - 0.5) * 0.35 * clear, 0.0);
                }
                if (kind == 4)   // planks: a repeat is one plank wide
                {
                    float row = floor(p.y);
                    float along = p.x / 7.0 + ImHash(float2(row, 3.7));
                    float seam = max(Rule(p.y, 0.035, w.y), Rule(along, 0.005, w.x / 7.0));
                    float plank = ImHash(float2(floor(along), row)) - 0.5;
                    float grain = ImNoise(float2(p.x * 1.5, p.y * 9.0)) - 0.5;
                    return float3(seam, 1.0 + plank * 0.3 * clear + grain * 0.25 * fine, 0.0);
                }
                if (kind == 5) return float3(max(Rule(p.x, 0.03, w.x), Rule(p.y, 0.03, w.y)), 1.0 + (ImHash(floor(p)) - 0.5) * 0.12 * clear, 0.0);    // tiles
                if (kind == 6) return float3(max(Rule(p.x, 0.012, w.x), Rule(p.y, 0.012, w.y)), 1.0 + (ImHash(floor(p)) - 0.5) * 0.16 * clear, 0.0);   // panels
                if (kind == 7)   // windows: panes in a wall, some of them lit after dark
                {
                    float pane = (1.0 - Rule(p.x, 0.2, w.x)) * (1.0 - Rule(p.y, 0.2, w.y));
                    return float3(pane, 1.0, pane * lerp(0.6, step(0.4, ImHash(floor(p) + 5.3)), clear));
                }
                if (kind == 8)   // dots
                {
                    float d = length(frac(p) - 0.5);
                    return float3(lerp(0.25, 1.0 - smoothstep(0.28 - one, 0.28 + one, d), clear), 1.0, 0.0);
                }
                if (kind == 9) return float3(lerp(0.3, smoothstep(0.35, 0.7, ImFbm(p * 2.0)) * 0.6, clear), 1.0, 0.0);   // noise
                if (kind == 10)   // scales: rows of round ends, each lapping the row under it
                {
                    float2 q = float2(p.x, p.y * 2.0);
                    q.x += frac(floor(q.y) * 0.5);
                    float2 f = frac(q);
                    float across = f.x - 0.5;
                    float above = f.y - (1.0 - 2.0 * sqrt(max(0.25 - across * across, 0.0)));   // over the rim of this row's scale
                    float rim = 1.0 - smoothstep(0.08, 0.12 + one * 2.0, abs(above));
                    return float3(lerp(0.25, rim, clear), 1.0 + (above > 0.0 ? 0.12 - 0.25 * above : -0.12) * clear, 0.0);
                }
                if (kind == 11)   // camo
                {
                    float blotch = smoothstep(0.5 - one, 0.52 + one, ImFbm(p * 2.0));
                    float dark = smoothstep(0.55 - one, 0.57 + one, ImFbm(p * 2.0 + 41.3));
                    return float3(lerp(0.5, blotch, clear), 1.0 - 0.4 * lerp(0.35, dark, clear), 0.0);
                }
                if (kind == 12) return float3(max(Rule(p.x, 0.06, w.x), Rule(p.y, 0.06, w.y)), 1.0, 0.0);   // grid
                if (kind == 13)   // grain
                {
                    float streak = ImNoise(float2(p.x, p.y * 12.0 + ImNoise(p * 1.7) * 2.0));
                    return float3(lerp(0.25, smoothstep(0.4, 0.8, streak) * 0.55, fine), 1.0, 0.0);
                }
                return float3(0.0, 1.0, 0.0);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 w = clamp(fwidth(i.surface.xy), 0.0001, 0.5);   // measured before any branch
                half3 base = i.albedo.rgb;
                half emit = i.normal.a;
                half window = i.light.a;

                int kind = (int)(i.surface.z + 0.5);
                if (kind > 0)
                {
                    float3 drawn = Pattern(kind, i.surface.xy, w);
                    base = lerp(base * drawn.y, i.ink.rgb, saturate(drawn.x));
                    half lamp = drawn.z * _ImNight;
                    emit = max(emit, lamp);
                    window = max(window, lamp);
                }

                float3 n = normalize(i.normal.xyz);
                float3 v = normalize(i.view);
                half3 col = ImShoulder(base * i.light.rgb);

                if (i.look.x > 0.0)
                {
                    half3 own = lerp(half3(1.0, 1.0, 1.0), base, i.look.w);   // metal colours what it reflects
                    float graze = 1.0 - saturate(dot(n, v));
                    float graze2 = graze * graze;
                    half mirror = saturate(i.look.z + (1.0 - i.look.z) * graze2 * graze2 * graze * saturate(i.look.x) * 0.8);
                    // the sky above a firm horizon; in a room, its own light from overhead
                    float up = reflect(-v, n).y;
                    half3 sky = lerp(_ImAmbGround.rgb, _ImAmbSky.rgb * (1.15 + 0.35 * up), smoothstep(-0.15, 0.2, up));
                    half3 room = i.light.rgb * (0.65 + 0.45 * up);
                    col = lerp(col, lerp(room, sky, i.surface.w) * own, mirror);

                    float3 halfway = normalize(v + _ImSunDir.xyz);
                    float shine = pow(max(dot(n, halfway), 0.0001), i.look.y) * i.look.x * i.surface.w;
                    col += _ImSunColor.rgb * own * (shine * step(0.0, dot(n, _ImSunDir.xyz)));
                }

                half3 warm = half3(1.25, 0.95, 0.5) * (0.35 + base.g * 1.1);
                col = lerp(col, lerp(base * ImGlowGain(), warm, window), emit);
                return half4(lerp(col, _ImFogColor.rgb, i.albedo.a), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
