// Editor-only stand-in for the game's CoreKeeper/Water shader, the real one needs PugRP.
// PugMapLayerMesh swaps water materials over to this, the property names match so they keep their colors.
Shader "Hidden/ModSDK/Water"
{
	Properties
	{
		[HideInInspector] [NoScaleOffset] _MainTex ("Texture", 2D) = "black" {}
		_WaterColor ("Color", Color) = (0.03, 0.16, 0.32, 1)
		_FoamColor1 ("Foam Color 1", Color) = (0.90, 0.90, 0.95, 1.00)
		_FoamColor2 ("Foam Color 2", Color) = (0.67, 0.80, 1.00, 0.50)
		_FoamColor3 ("Foam Color 3", Color) = (0.60, 0.69, 1.00, 0.25)
		[Toggle(USE_TILESHEET_FOAM_COLOR)] _UseTilesheetFoamColor ("Use Tilesheet Foam Color", Float) = 0
		[HDR] _FoamEmissiveColor ("Foam Emissive Color", Color) = (0, 0, 0, 0)
		_FoamOffsetScrollSpeed ("Warp Scroll Speed", Float) = 0.2
	}
	SubShader
	{
		Tags { "RenderType"="Opaque" "Queue"="Geometry" }

		Pass
		{
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma shader_feature_local USE_TILESHEET_FOAM_COLOR

			#include "UnityCG.cginc"

			#define PIXELS_PER_UNIT 16

			sampler2D _MainTex;
			float4 _MainTex_TexelSize;

			float4 _WaterColor;
			float4 _FoamColor1;
			float4 _FoamColor2;
			float4 _FoamColor3;
			float3 _FoamEmissiveColor;
			float _FoamOffsetScrollSpeed;

			struct appdata
			{
				float4 vertex : POSITION;
				float2 uv : TEXCOORD0;
			};

			struct v2f
			{
				float4 vertex : SV_POSITION;
				float2 uv : TEXCOORD0;
				float3 positionWS : TEXCOORD1;
			};

			v2f vert(appdata v)
			{
				v2f o;
				o.vertex = UnityObjectToClipPos(v.vertex);
				o.uv = v.uv;
				o.positionWS = mul(unity_ObjectToWorld, v.vertex).xyz;
				return o;
			}

			// Same as the game, offsets the uv in texels but never leaves the current 16x16 tile
			float2 SafeUVDistort(float2 uv, float2 distortion)
			{
				float2 tileStart = floor(uv * _MainTex_TexelSize.zw / PIXELS_PER_UNIT) * PIXELS_PER_UNIT;
				return clamp(uv * _MainTex_TexelSize.zw + distortion, tileStart + 0.5, tileStart + PIXELS_PER_UNIT - 0.5) * _MainTex_TexelSize.xy;
			}

			float4 frag(v2f i) : SV_Target
			{
				// Snap to the pixel grid so the movement stays pixel art
				float2 pixelPosition = floor(i.positionWS.xz * PIXELS_PER_UNIT) / PIXELS_PER_UNIT;
				float time = _Time.y;

				float3 color = _WaterColor.rgb;

				// Wobble the tilesheet foam by a pixel, the game uses a flow map and the wave normals for this
				float wobbleTime = time * max(_FoamOffsetScrollSpeed, 0.05) * 10.0;
				float2 foamWobble = float2(sin(pixelPosition.y * 3.0 + wobbleTime), cos(pixelPosition.x * 3.0 + wobbleTime * 0.8));
				float2 foamUV = SafeUVDistort(i.uv, round(foamWobble));
				float4 tilesheet = tex2Dlod(_MainTex, float4(foamUV, 0, 0));

#if USE_TILESHEET_FOAM_COLOR
				float4 foamColor = tilesheet;
#else
				// The tilesheet alpha picks one of the three foam colors, same thresholds as the game
				float4 foamColor = lerp(_FoamColor3, lerp(_FoamColor2, _FoamColor1, tilesheet.a > 0.7746), tilesheet.a > 0.5477);
				foamColor.a *= tilesheet.a > 0;
#endif

				color = lerp(color, foamColor.rgb * (1.0 + _FoamEmissiveColor), foamColor.a);

				return float4(max(0.0, color), 1.0);
			}
			ENDCG
		}
	}
	Fallback "Diffuse"
}
