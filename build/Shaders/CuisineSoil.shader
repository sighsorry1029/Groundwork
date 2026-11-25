Shader "Groundwork/CuisineSoil"
{
    Properties
    {
        _MainTex ("Soil", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _BumpMap ("Normal", 2D) = "bump" {}
        _BumpScale ("Relief", Float) = 1
        _EmissionMap ("Emission", 2D) = "black" {}
        _EmissionStrength ("Emission strength", Float) = 0
        _Glow ("Glow", Float) = 0
        _Unlit ("Unlit", Float) = 0
        _ClearedMaskTex ("Terrain paint", 2D) = "black" {}
        _Tess ("Terrain tessellation", Float) = 4
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "DisableBatching"="True" }
        Offset 0, -1
        CGPROGRAM
        #pragma target 4.6
        #pragma surface surf Lambert alpha:fade tessellate:tess vertex:drape fullforwardshadows nometa exclude_path:deferred
        #pragma only_renderers d3d11 vulkan
        #include "Tessellation.cginc"

        sampler2D _MainTex, _BumpMap, _EmissionMap, _ClearedMaskTex;
        float4 _Color, _SoilDisc;
        float _Tess, _WaterLevel, _HeightmapY, _BumpScale, _Glow, _EmissionStrength, _Unlit;

        struct Input { float2 uv_ClearedMaskTex; float2 uv2_ClearedMaskTex; float3 worldPos; };

        float4 tess(appdata_full a, appdata_full b, appdata_full c)
        {
            return UnityDistanceBasedTess(a.vertex, b.vertex, c.vertex, 10, 50, _Tess);
        }

        float biomeWeight(float4 color, float4 biome)
        {
            float4 d = abs(color - biome);
            return saturate(1 - max(max(d.x, d.y), max(d.z, d.w)));
        }

        // Match the near Custom/Heightmap domain stage. The original control
        // triangles, paint UVs and biome colors are supplied by the terrain tile.
        void drape(inout appdata_full v)
        {
            float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
            float2 uv = v.texcoord.xy;
            float4 paint = tex2Dlod(_ClearedMaskTex, float4(uv, 0, 0));
            float snow = biomeWeight(v.color, float4(0,1,0,0));
            float ash = biomeWeight(v.color, float4(1,0,0,1));
            float mist = biomeWeight(v.color, float4(0,0,1,1));
            float unpaintedSnow = snow * (1 - saturate(paint.r + paint.g + 10 * paint.b));
            float baseY = world.y - _HeightmapY;
            float northernEdge = 12000 + 100 * sin(20 * atan2(world.x, world.z));
            bool north = length(world.xz + float2(0,4000)) > northernEdge;
            float snowDepth = .1 * unpaintedSnow;
            if (north)
                snowDepth = (snowDepth + 2.1 * snow * paint.g * (1 - saturate(paint.r + 10 * paint.b)))
                    * smoothstep(0, 2.2, world.y - _WaterLevel);
            float height = baseY + snowDepth + ash * (.1 + .8 * paint.a);
            if (!north && all(uv >= .001) && all(uv <= .999))
            {
                float amplitude = (1 - unpaintedSnow) * (1 - mist) * (.25 - .15 * saturate(10 * paint.b + 4 * paint.r));
                height += amplitude * sin(1.4 * world.x) * cos(1.5 * world.z) * sin(2.235 * world.x) * cos(2.435 * world.z);
            }
            float lod = 2 * smoothstep(100, 300, distance(world.xz, _WorldSpaceCameraPos.xz));
            height += height > _WaterLevel ? lod : -lod;
            v.vertex.y += height - baseY + .001;
        }

        // Keep in step with CuisineSoilOverlay.BedAlpha on non-tessellated terrain.
        float bedAlpha(uint bed, uint corner, float2 cellUV, float2 world)
        {
            if (bed == 15 || bed == 0) return 1; // Interior, or a marker disc.
            float2 d = abs(cellUV - .5);
            bool acrossX = (bed & (1u << (corner ^ 1u))) != 0u;
            bool acrossZ = (bed & (1u << (corner ^ 2u))) != 0u;
            float inset;
            if (!acrossX && !acrossZ) inset = .32 - length(max(.32 - d, 0));
            else if (!acrossX) inset = d.x;
            else if (!acrossZ) inset = d.y;
            else inset = length(d); // Opposite corner is empty.
            if (inset >= .24) return 1;
            float variation = .5 + .25 * (sin(dot(world, float2(8.3, 2.1))) + sin(dot(world, float2(4.2, -10.7))));
            return smoothstep(.01 + .06 * variation, .16 + .08 * variation, inset);
        }

        void surf(Input IN, inout SurfaceOutput o)
        {
            float r = distance(IN.worldPos.xz, _SoilDisc.xy) / _SoilDisc.z;
            clip(1 - r);
            // Placement uses the nearest paint texel, while terrain displacement
            // uses its filtered value. Keep exhausted cells out of the decal.
            float2 cellUV = frac(IN.uv_ClearedMaskTex * _SoilDisc.w);
            float2 quadrant = step(.5, cellUV);
            uint corner = (uint)(quadrant.x + 2 * quadrant.y);
            uint2 masks = (uint2)floor(IN.uv2_ClearedMaskTex + .5);
            clip((float)((masks.x >> corner) & 1u) - .5);
            float2 uv = IN.worldPos.xz / 3;
            fixed4 soil = tex2D(_MainTex, uv) * _Color;
            o.Alpha = bedAlpha(masks.y, corner, cellUV, IN.worldPos.xz) * (1 - smoothstep(.9, 1, r)) * lerp(1, soil.a, _Unlit);
            o.Albedo = soil.rgb * (1 - _Unlit);
            half3 normal = UnpackNormal(tex2D(_BumpMap, uv));
            normal.xy *= _BumpScale;
            o.Normal = normalize(normal);
            o.Emission = soil.rgb * (_Unlit + _Glow) + tex2D(_EmissionMap, uv).rgb * _EmissionStrength;
        }
        ENDCG
    }
    FallBack Off
}
