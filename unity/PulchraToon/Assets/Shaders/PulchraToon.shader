// Her hideout look, close to her ZZZ one: flat light and shadow split at a soft edge, the split moved by her own
// shadow-threshold map, a tinted shadow colour, a little specular on metal, a rim, and a dark outline (inverted hull).
// Built-in render pipeline, one forward pass. The hideout has no directional light, and Unity's own choice of which
// point and spot lights reach a forward object changes as she walks, which made her brightness jump. So her lights
// come from the mod instead (HideoutLights): up to 16 near her, each faded in and out over time, in _PL* arrays.
// Those lights cast no shadows onto her; she still casts hers.
// Maps from her ZZZ export: _MainTex = _D, _LightMap = _A (G: where shadow comes earlier or later), _MatMap = _M
// (G: metal, B: specular). Without them (her face) the plain split is used.
Shader "Pulchra/Toon"
{
    Properties
    {
        _MainTex ("Colour (_D)", 2D) = "white" {}
        _LightMap ("Shadow threshold (_A, G)", 2D) = "gray" {}
        _MatMap ("Metal and specular (_M, G and B)", 2D) = "black" {}
        _ShadowColor ("Shadow tint", Color) = (0.72, 0.62, 0.70, 1)
        _ShadowEdge ("Where the shadow starts", Range(-1, 1)) = 0.05
        _ShadowSoftness ("Shadow edge softness", Range(0.001, 1)) = 0.15
        _ThresholdWeight ("How much the threshold map moves the edge", Range(0, 1)) = 0.6
        _Ambient ("Ambient light share", Range(0, 4)) = 0.55
        _SpecPower ("Specular sharpness", Range(1, 128)) = 40
        _SpecStrength ("Specular strength", Range(0, 2)) = 0.6
        _RimColor ("Rim colour", Color) = (1, 0.95, 0.9, 1)
        _RimStrength ("Rim strength", Range(0, 1)) = 0.25
        _RimWidth ("Rim width", Range(0.01, 1)) = 0.25
        _OutlineColor ("Outline colour (times the colour map)", Color) = (0.35, 0.28, 0.30, 1)
        _OutlineWidth ("Outline width, metres", Range(0, 0.01)) = 0.0012
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.3
        _Exposure ("Overall brightness", Range(0, 4)) = 1
        _MaxBrightness ("Brightest a pixel may be", Range(0.5, 16)) = 3
        _LightKnee ("Most light she takes: more is squeezed towards this", Range(0.05, 8)) = 1
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    #define PL_MAX 16

    sampler2D _MainTex; float4 _MainTex_ST;
    sampler2D _LightMap;
    sampler2D _MatMap;
    fixed4 _ShadowColor;
    float _ShadowEdge, _ShadowSoftness, _ThresholdWeight, _Ambient;
    float _SpecPower, _SpecStrength;
    fixed4 _RimColor;
    float _RimStrength, _RimWidth;
    fixed4 _OutlineColor;
    float _OutlineWidth, _Cutoff, _Exposure, _MaxBrightness, _LightKnee;

    // From HideoutLights: position and 1/range^2; colour times intensity times its fade; spot direction and the cosine
    // of half its outer angle (-2 for a point light); the cosine of half the inner angle.
    float4 _PLPos[PL_MAX];
    float4 _PLColor[PL_MAX];
    float4 _PLSpot[PL_MAX];
    float4 _PLSpotInner[PL_MAX];
    float _PLCount;
    float4 _PLAmbient;

    // A zero vector must not become NaN, which the game's bloom turns into a white glow.
    float3 SafeNormalize(float3 x)
    {
        float lengthSq = dot(x, x);
        return lengthSq > 1e-10 ? x * rsqrt(lengthSq) : float3(0, 1, 0);
    }

    fixed4 Finish(fixed3 c)
    {
        return fixed4(min(max(c * _Exposure, 0), _MaxBrightness), 1);
    }

    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float3 worldNormal : TEXCOORD1;
        float3 worldPos : TEXCOORD2;
        UNITY_FOG_COORDS(3)
    };

    v2f vert(appdata_full v)
    {
        v2f o;
        UNITY_INITIALIZE_OUTPUT(v2f, o);
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
        o.worldNormal = UnityObjectToWorldNormal(v.normal);
        o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
        UNITY_TRANSFER_FOG(o, o.pos);
        return o;
    }

    // Unity's own falloff, close enough: bright near the light, reaching 0 at its range.
    float Falloff(float distanceSq, float invRangeSq)
    {
        float x = distanceSq * invRangeSq;
        float edge = saturate(1 - x * x);
        return edge * edge / (1 + 25 * x);
    }

    // The light reaching a pixel is gathered first (on her lit side, on her shadowed side, ambient), then squeezed
    // as a whole so it rises gently to _LightKnee: the game's lights are bright HDR values, and taken as they are
    // she glowed next to a lamp. Hue is kept; only the amount is squeezed.
    fixed3 Shade(v2f i, fixed3 albedo)
    {
        float3 n = SafeNormalize(i.worldNormal);
        float3 v = SafeNormalize(_WorldSpaceCameraPos - i.worldPos);
        float threshold = tex2D(_LightMap, i.uv).g;
        fixed4 mat = tex2D(_MatMap, i.uv);
        float edge = _ShadowEdge + (0.5 - threshold) * _ThresholdWeight;
        fixed3 shadowed = albedo * _ShadowColor.rgb;
        float3 onLit = 0;
        float3 onShadow = 0;
        float3 specular = 0;
        int count = (int)_PLCount;
        for (int k = 0; k < PL_MAX; k++)
        {
            if (k >= count)
            {
                break;
            }
            float3 toLight = _PLPos[k].xyz - i.worldPos;
            float distanceSq = dot(toLight, toLight);
            float3 l = toLight * rsqrt(max(distanceSq, 1e-6));
            float strength = Falloff(distanceSq, _PLPos[k].w);
            if (_PLSpot[k].w > -1.5)
            {
                strength *= smoothstep(_PLSpot[k].w, _PLSpotInner[k].x, dot(-l, _PLSpot[k].xyz));
            }
            float3 light = _PLColor[k].rgb * strength;
            float lit = smoothstep(edge - _ShadowSoftness, edge + _ShadowSoftness, dot(n, l));
            onLit += light * lit;
            onShadow += light * (1 - lit);
            float3 h = SafeNormalize(l + v);
            specular += pow(saturate(dot(n, h)), _SpecPower) * mat.b * _SpecStrength * lit * lerp(light, albedo * light, mat.g);
        }
        float3 ambient = _PLAmbient.rgb * _Ambient;
        float3 total = onLit + onShadow + ambient;
        float amount = max(max(total.r, total.g), max(total.b, 1e-5));
        float squeeze = _LightKnee * (1 - exp(-amount / _LightKnee)) / amount;
        fixed3 colour = (albedo * onLit + shadowed * onShadow + lerp(shadowed, albedo, 0.5) * ambient + specular) * squeeze;
        float rim = smoothstep(1 - _RimWidth, 1, 1 - saturate(dot(n, v)));
        colour += rim * _RimStrength * _RimColor.rgb * (_PLAmbient.rgb + onLit) * squeeze;
        return colour;
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma target 3.5
            fixed4 frag(v2f i, fixed facing : VFACE) : SV_Target
            {
                fixed4 albedo = tex2D(_MainTex, i.uv);
                clip(albedo.a - _Cutoff);
                if (facing < 0) i.worldNormal = -i.worldNormal;
                fixed4 c = Finish(Shade(i, albedo.rgb));
                UNITY_APPLY_FOG(i.fogCoord, c);
                return c;
            }
            ENDCG
        }

        // Outline: the back faces pushed out along the normal, drawn in a dark tint of her colour.
        Pass
        {
            Name "OUTLINE"
            Tags { "LightMode" = "Always" }
            Cull Front
            CGPROGRAM
            #pragma vertex overt
            #pragma fragment ofrag
            #pragma multi_compile_fog
            struct o2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };
            o2f overt(appdata_base v)
            {
                o2f o;
                float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 n = SafeNormalize(UnityObjectToWorldNormal(v.normal));
                // A little wider with distance, so the line does not vanish far away.
                float grow = _OutlineWidth * clamp(distance(world, _WorldSpaceCameraPos) * 0.5 + 0.5, 1, 3);
                o.pos = mul(UNITY_MATRIX_VP, float4(world + n * grow, 1));
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }
            fixed4 ofrag(o2f i) : SV_Target
            {
                fixed4 albedo = tex2D(_MainTex, i.uv);
                clip(albedo.a - _Cutoff);
                fixed4 c = Finish(albedo.rgb * _OutlineColor.rgb);
                UNITY_APPLY_FOG(i.fogCoord, c);
                return c;
            }
            ENDCG
        }

        // Shadows she casts.
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            CGPROGRAM
            #pragma vertex svert
            #pragma fragment sfrag
            #pragma multi_compile_shadowcaster
            struct s2f
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
            };
            s2f svert(appdata_base v)
            {
                s2f o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                return o;
            }
            float4 sfrag(s2f i) : SV_Target
            {
                clip(tex2D(_MainTex, i.uv).a - _Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    FallBack Off
}
