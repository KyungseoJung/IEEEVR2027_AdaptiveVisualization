// Skinned hand with per-finger alpha / highlight / outline. Single Pass Instanced safe.
// TEXCOORD2: x = finger group (0 thumb .. 4 little, 5 palm), y = fingertip weight (0..1).
// Per-group values are packed as float4 (groups 0-3) + float4.xy (groups 4-5):
//   _AB* body alpha, _AT* tip alpha, _HB* body highlight, _HT* tip highlight.
Shader "TaskViz/HandSkin"
{
    Properties
    {
        _SkinColor ("Skin", Color) = (0.93, 0.77, 0.66, 1)
        _HLColor ("Highlight", Color) = (0.10, 0.85, 1.00, 1)
        _OutlineColor ("Outline", Color) = (0.00, 1.00, 0.90, 1)
        _OutlineWidth ("Outline Width (m)", Float) = 0.0025
        _AB0 ("", Vector) = (1,1,1,1)
        _AB1 ("", Vector) = (1,1,0,0)
        _AT0 ("", Vector) = (1,1,1,1)
        _AT1 ("", Vector) = (1,1,0,0)
        _HB0 ("", Vector) = (0,0,0,0)
        _HB1 ("", Vector) = (0,0,0,0)
        _HT0 ("", Vector) = (0,0,0,0)
        _HT1 ("", Vector) = (0,0,0,0)
    }

    CGINCLUDE
    #include "UnityCG.cginc"
    float4 _AB0, _AB1, _AT0, _AT1, _HB0, _HB1, _HT0, _HT1;

    float Pick(float4 a, float4 b, float g)
    {
        float4 m0 = float4(g < 0.5, abs(g - 1) < 0.5, abs(g - 2) < 0.5, abs(g - 3) < 0.5);
        float2 m1 = float2(abs(g - 4) < 0.5, g > 4.5);
        return dot(a, m0) + dot(b.xy, m1);
    }

    void GroupValues(float2 tag, out float alpha, out float hl)
    {
        alpha = lerp(Pick(_AB0, _AB1, tag.x), Pick(_AT0, _AT1, tag.x), saturate(tag.y));
        hl = lerp(Pick(_HB0, _HB1, tag.x), Pick(_HT0, _HT1, tag.x), saturate(tag.y));
    }
    ENDCG

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }

        // Depth for clearly visible parts only, so ghosted parts never hide the shown fingertips.
        Pass
        {
            ZWrite On
            ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct appdata { float4 vertex : POSITION; float2 tag : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float a : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                float hl;
                GroupValues(v.tag, o.a, hl);
                return o;
            }
            fixed4 frag (v2f i) : SV_Target { clip(i.a - 0.5); return 0; }
            ENDCG
        }

        // Outline (inverted hull) where highlighted.
        Pass
        {
            Cull Front
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            fixed4 _OutlineColor;
            float _OutlineWidth;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 tag : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float a : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float alpha, hl;
                GroupValues(v.tag, alpha, hl);
                float3 w = mul(unity_ObjectToWorld, v.vertex).xyz;
                w += normalize(UnityObjectToWorldNormal(v.normal)) * _OutlineWidth * step(0.3, hl);
                o.pos = UnityWorldToClipPos(w);
                o.a = alpha * hl;
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                clip(i.a - 0.05);
                return fixed4(_OutlineColor.rgb, _OutlineColor.a * i.a);
            }
            ENDCG
        }

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Lighting.cginc"
            fixed4 _SkinColor, _HLColor;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 tag : TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; float2 ah : TEXCOORD1; float3 v : TEXCOORD2; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.n = UnityObjectToWorldNormal(v.normal);
                o.v = WorldSpaceViewDir(v.vertex);
                float alpha, hl;
                GroupValues(v.tag, alpha, hl);
                o.ah = float2(alpha, hl);
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 n = normalize(i.n);
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                float ndl = saturate(dot(n, l)) * 0.85 + 0.15;          // soft wrap lighting for skin
                float rim = pow(1 - saturate(dot(n, normalize(i.v))), 3);
                float3 baseC = lerp(_SkinColor.rgb, _HLColor.rgb, i.ah.y);
                float3 c = baseC * (ShadeSH9(float4(n, 1)) + ndl * _LightColor0.rgb * 0.75)
                         + rim * 0.15 + _HLColor.rgb * 0.35 * i.ah.y;
                return fixed4(c, i.ah.x);
            }
            ENDCG
        }
    }
}
