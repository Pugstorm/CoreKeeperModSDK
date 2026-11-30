// Editor counterpart for imported PixelArtShading materials. The exported shader
// contains no game shader implementation; retain its authored palette and mesh data.
Shader "Hidden/ModSDK/EntityPreviewMesh"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ShadingProfile ("Shading palette", 2D) = "white" {}
        _ShadingExponent ("Shading exponent", Float) = 1
        _Curvature ("Curvature", Float) = 0
        _CurvatureCenter ("Curvature center", Float) = 0.5
        _Occlusion ("Occlusion", Float) = 0
        _Alpha ("Alpha", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        ZWrite On
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _ShadingProfile;
            float4 _MainTex_ST;
            float _ShadingExponent, _Curvature, _CurvatureCenter, _Occlusion, _Alpha;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 vertex : SV_POSITION; float3 normal : TEXCOORD0; float2 uv : TEXCOORD1; float4 color : COLOR; };
            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.normal = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(v.normal));
                o.uv = v.uv; o.color = v.color;
                return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                // Vertex alpha stores emissive data in these meshes, not transparency.
                clip(_Alpha - 0.01);
                float key = dot(normalize(i.normal), normalize(float3(-0.3, 0.7, -1))) * 0.5 + 0.5;
                key = pow(saturate(key), max(0.01, _ShadingExponent));
                key += max(0, i.color.r - _CurvatureCenter) * _Curvature;
                key *= pow(max(0.001, i.color.g), _Occlusion);
                return fixed4(tex2D(_ShadingProfile, float2(key, i.uv.y)).rgb * tex2D(_MainTex, TRANSFORM_TEX(i.uv, _MainTex)).rgb, 1);
            }
            ENDCG
        }
    }
}
