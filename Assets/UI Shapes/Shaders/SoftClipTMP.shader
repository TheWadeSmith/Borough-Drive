// TMP-compatible SDF text shader with the UI Shapes rounded soft clip.
// Derived from TextMeshPro's "TMP_SDF-Mobile" shader (Unity Companion License) so that
// soft-clipped text keeps the Mobile Distance Field feature set: face, outline and
// underlay (with their material keywords). Not supported while clipped: the non-mobile
// Distance Field extras (bevel, glow, lighting, textured face/outline).
//
// Used by MaskingMode.Soft: UIShape swaps a text's material for a variant of this shader;
// the variant is created from the text's own material, so all properties and enabled
// keywords (OUTLINE_ON, UNDERLAY_ON, ...) carry over by name.
//
// Differences from the TMP original:
// - shader_feature -> multi_compile: variants are enabled at runtime on cloned materials,
//   so the build cannot strip keyword variants based on serialized materials.
// - pixel_t carries the canvas-space vertex position (TEXCOORD5).
// - PixShader applies the analytic rounded clip from the _RoundedClipRect globals.
//   Output stays premultiplied (Blend One OneMinusSrcAlpha), so the clip scales the
//   whole color, and fully clipped pixels contribute nothing.
// - Supports BOTH TMP mesh layouts: TMP 3.x (Unity 2022.3) stores the per-vertex SDF
//   scale in uv1.y with uv0 as float2; the uGUI 2.x TMP (Unity 6) stores it in uv0.w
//   and leaves uv1 unset. The layout is detected per vertex from the data itself
//   (unset uv1.y reads 0; the real scale is never 0), so one shader serves both.
//   Reading the wrong channel renders mushy low-contrast glyphs at large sizes.
// - Includes the newer TMP's _UIMaskSoftness (RectMask2D) and gamma vertex color
//   handling; both degrade to no-ops on 2022.3 where those uniforms stay 0.
Shader "UI Shapes/SoftClipTMP" {

Properties {
	[HDR]_FaceColor     ("Face Color", Color) = (1,1,1,1)
	_FaceDilate			("Face Dilate", Range(-1,1)) = 0

	[HDR]_OutlineColor	("Outline Color", Color) = (0,0,0,1)
	_OutlineWidth		("Outline Thickness", Range(0,1)) = 0
	_OutlineSoftness	("Outline Softness", Range(0,1)) = 0

	[HDR]_UnderlayColor	("Border Color", Color) = (0,0,0,.5)
	_UnderlayOffsetX 	("Border OffsetX", Range(-1,1)) = 0
	_UnderlayOffsetY 	("Border OffsetY", Range(-1,1)) = 0
	_UnderlayDilate		("Border Dilate", Range(-1,1)) = 0
	_UnderlaySoftness 	("Border Softness", Range(0,1)) = 0

	_WeightNormal		("Weight Normal", float) = 0
	_WeightBold			("Weight Bold", float) = .5

	_ShaderFlags		("Flags", float) = 0
	_ScaleRatioA		("Scale RatioA", float) = 1
	_ScaleRatioB		("Scale RatioB", float) = 1
	_ScaleRatioC		("Scale RatioC", float) = 1

	_MainTex			("Font Atlas", 2D) = "white" {}
	_TextureWidth		("Texture Width", float) = 512
	_TextureHeight		("Texture Height", float) = 512
	_GradientScale		("Gradient Scale", float) = 5
	_ScaleX				("Scale X", float) = 1
	_ScaleY				("Scale Y", float) = 1
	_PerspectiveFilter	("Perspective Correction", Range(0, 1)) = 0.875
	_Sharpness			("Sharpness", Range(-1,1)) = 0

	_VertexOffsetX		("Vertex OffsetX", float) = 0
	_VertexOffsetY		("Vertex OffsetY", float) = 0

	_ClipRect			("Clip Rect", vector) = (-32767, -32767, 32767, 32767)
	_MaskSoftnessX		("Mask SoftnessX", float) = 0
	_MaskSoftnessY		("Mask SoftnessY", float) = 0

	_StencilComp		("Stencil Comparison", Float) = 8
	_Stencil			("Stencil ID", Float) = 0
	_StencilOp			("Stencil Operation", Float) = 0
	_StencilWriteMask	("Stencil Write Mask", Float) = 255
	_StencilReadMask	("Stencil Read Mask", Float) = 255

	_CullMode			("Cull Mode", Float) = 0
	_ColorMask			("Color Mask", Float) = 15

	// Declared, not just used as uniforms: the mask sets these per MATERIAL, and
	// Material.SetVector drops any name the shader does not declare (see UIShape.shader).
	[HideInInspector] _RoundedClipRect		("Clip Rect", Vector) = (0, 0, 0, 0)
	[HideInInspector] _RoundedClipRadii		("Clip Radii", Vector) = (0, 0, 0, 0)
	[HideInInspector] _RoundedClipStyle		("Clip Corner Style", Float) = 0
	[HideInInspector] _RoundedClipExponent	("Clip Squircle Exponent", Float) = 2
	[HideInInspector] _RoundedClipSkew		("Clip Skew", Vector) = (0, 0, 0, 0)
	[HideInInspector] _RoundedClipSoftness	("Clip Softness", Vector) = (0, 0, 0, 0)
}

SubShader {
	Tags
	{
		"Queue"="Transparent"
		"IgnoreProjector"="True"
		"RenderType"="Transparent"
	}

	Stencil
	{
		Ref [_Stencil]
		Comp [_StencilComp]
		Pass [_StencilOp]
		ReadMask [_StencilReadMask]
		WriteMask [_StencilWriteMask]
	}

	Cull [_CullMode]
	ZWrite Off
	Lighting Off
	Fog { Mode Off }
	ZTest [unity_GUIZTestMode]
	Blend One OneMinusSrcAlpha
	ColorMask [_ColorMask]

	Pass {
		CGPROGRAM
		#pragma vertex VertShader
		#pragma fragment PixShader
		// multi_compile (not shader_feature): keywords are enabled at runtime on cloned
		// materials, so every variant must survive build stripping
		#pragma multi_compile __ OUTLINE_ON
		#pragma multi_compile __ UNDERLAY_ON UNDERLAY_INNER

		#pragma multi_compile __ UNITY_UI_CLIP_RECT
		#pragma multi_compile __ UNITY_UI_ALPHACLIP

		#include "UnityCG.cginc"
		#include "UnityUI.cginc"

		// inlined subset of TMPro_Properties.cginc (the uniforms this pass uses)
		uniform fixed4		_FaceColor;
		uniform float		_FaceDilate;
		uniform fixed4		_OutlineColor;
		uniform float		_OutlineWidth;
		uniform float		_OutlineSoftness;
		uniform fixed4		_UnderlayColor;
		uniform float		_UnderlayOffsetX;
		uniform float		_UnderlayOffsetY;
		uniform float		_UnderlayDilate;
		uniform float		_UnderlaySoftness;
		uniform float		_WeightNormal;
		uniform float		_WeightBold;
		uniform float		_ScaleRatioA;
		uniform float		_ScaleRatioC;
		uniform float		_VertexOffsetX;
		uniform float		_VertexOffsetY;
		uniform float4		_ClipRect;
		uniform float		_MaskSoftnessX;
		uniform float		_MaskSoftnessY;
		uniform sampler2D	_MainTex;
		uniform float		_TextureWidth;
		uniform float		_TextureHeight;
		uniform float 		_GradientScale;
		uniform float		_ScaleX;
		uniform float		_ScaleY;
		uniform float		_PerspectiveFilter;
		uniform float		_Sharpness;

		// newer TMP/uGUI uniforms; stay 0 on 2022.3 (declared-but-unset), degrading to no-ops
		uniform float		_UIMaskSoftnessX;
		uniform float		_UIMaskSoftnessY;
		uniform int			_UIVertexColorAlwaysGammaSpace;

		#include "UIShapesCommon.cginc"

		struct vertex_t {
			UNITY_VERTEX_INPUT_INSTANCE_ID
			float4	vertex			: POSITION;
			float3	normal			: NORMAL;
			fixed4	color			: COLOR;
			float4	texcoord0		: TEXCOORD0;	// xy: glyph UV; w: SDF scale (uGUI 2.x TMP layout)
			float2	texcoord1		: TEXCOORD1;	// y: SDF scale (TMP 3.x layout; unset reads 0 on uGUI 2.x)
		};

		struct pixel_t {
			UNITY_VERTEX_INPUT_INSTANCE_ID
			UNITY_VERTEX_OUTPUT_STEREO
			float4	vertex			: SV_POSITION;
			fixed4	faceColor		: COLOR;
			fixed4	outlineColor	: COLOR1;
			float4	texcoord0		: TEXCOORD0;			// Texture UV, Mask UV
			half4	param			: TEXCOORD1;			// Scale(x), BiasIn(y), BiasOut(z), Bias(w)
			half4	mask			: TEXCOORD2;			// Position in clip space(xy), Softness(zw)
			#if (UNDERLAY_ON | UNDERLAY_INNER)
			float4	texcoord1		: TEXCOORD3;			// Texture UV, alpha, reserved
			half2	underlayParam	: TEXCOORD4;			// Scale(x), Bias(y)
			#endif
			float4	worldPosition	: TEXCOORD5;			// canvas-space position for the rounded clip
		};

		pixel_t VertShader(vertex_t input)
		{
			pixel_t output;

			UNITY_INITIALIZE_OUTPUT(pixel_t, output);
			UNITY_SETUP_INSTANCE_ID(input);
			UNITY_TRANSFER_INSTANCE_ID(input, output);
			UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

			// per-vertex SDF scale: uv1.y on TMP 3.x, uv0.w on uGUI 2.x TMP (the real scale is
			// never 0, and each layout leaves the other channel at its 0 / 1 stream default)
			float rawScale = input.texcoord1.y != 0.0 ? input.texcoord1.y : input.texcoord0.w;
			float bold = step(rawScale, 0);

			float4 vert = input.vertex;
			vert.x += _VertexOffsetX;
			vert.y += _VertexOffsetY;
			float4 vPosition = UnityObjectToClipPos(vert);

			float2 pixelSize = vPosition.w;
			pixelSize /= float2(_ScaleX, _ScaleY) * abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));

			float scale = rsqrt(dot(pixelSize, pixelSize));
			scale *= abs(rawScale) * _GradientScale * (_Sharpness + 1);
			if(UNITY_MATRIX_P[3][3] == 0) scale = lerp(abs(scale) * (1 - _PerspectiveFilter), scale, abs(dot(UnityObjectToWorldNormal(input.normal.xyz), normalize(WorldSpaceViewDir(vert)))));

			float weight = lerp(_WeightNormal, _WeightBold, bold) / 4.0;
			weight = (weight + _FaceDilate) * _ScaleRatioA * 0.5;

			float layerScale = scale;

			scale /= 1 + (_OutlineSoftness * _ScaleRatioA * scale);
			float bias = (0.5 - weight) * scale - 0.5;
			float outline = _OutlineWidth * _ScaleRatioA * 0.5 * scale;

			// newer uGUI can deliver vertex colors in gamma space in linear projects
			if (_UIVertexColorAlwaysGammaSpace != 0 && !IsGammaSpace())
			{
				input.color.rgb = GammaToLinearSpace(input.color.rgb);
			}
			float opacity = input.color.a;
			#if (UNDERLAY_ON | UNDERLAY_INNER)
			opacity = 1.0;
			#endif

			fixed4 faceColor = fixed4(input.color.rgb, opacity) * _FaceColor;
			faceColor.rgb *= faceColor.a;

			fixed4 outlineColor = _OutlineColor;
			outlineColor.a *= opacity;
			outlineColor.rgb *= outlineColor.a;
			outlineColor = lerp(faceColor, outlineColor, sqrt(min(1.0, (outline * 2))));

			#if (UNDERLAY_ON | UNDERLAY_INNER)
			layerScale /= 1 + ((_UnderlaySoftness * _ScaleRatioC) * layerScale);
			float layerBias = (.5 - weight) * layerScale - .5 - ((_UnderlayDilate * _ScaleRatioC) * .5 * layerScale);

			float x = -(_UnderlayOffsetX * _ScaleRatioC) * _GradientScale / _TextureWidth;
			float y = -(_UnderlayOffsetY * _ScaleRatioC) * _GradientScale / _TextureHeight;
			float2 layerOffset = float2(x, y);
			#endif

			// Generate UV for the Masking Texture
			float4 clampedRect = clamp(_ClipRect, -2e10, 2e10);
			float2 maskUV = (vert.xy - clampedRect.xy) / (clampedRect.zw - clampedRect.xy);

			// Populate structure for pixel shader
			output.vertex = vPosition;
			output.worldPosition = vert;
			output.faceColor = faceColor;
			output.outlineColor = outlineColor;
			output.texcoord0 = float4(input.texcoord0.x, input.texcoord0.y, maskUV.x, maskUV.y);
			output.param = half4(scale, bias - outline, bias + outline, bias);
			const half2 maskSoftness = half2(max(_UIMaskSoftnessX, _MaskSoftnessX), max(_UIMaskSoftnessY, _MaskSoftnessY));
			output.mask = half4(vert.xy * 2 - clampedRect.xy - clampedRect.zw, 0.25 / (0.25 * maskSoftness + pixelSize.xy));
			#if (UNDERLAY_ON || UNDERLAY_INNER)
			output.texcoord1 = float4(input.texcoord0 + layerOffset, input.color.a, 0);
			output.underlayParam = half2(layerScale, layerBias);
			#endif

			return output;
		}

		// PIXEL SHADER
		fixed4 PixShader(pixel_t input) : SV_Target
		{
			UNITY_SETUP_INSTANCE_ID(input);

			half d = tex2D(_MainTex, input.texcoord0.xy).a * input.param.x;
			half4 c = input.faceColor * saturate(d - input.param.w);

			#ifdef OUTLINE_ON
			c = lerp(input.outlineColor, input.faceColor, saturate(d - input.param.z));
			c *= saturate(d - input.param.y);
			#endif

			#if UNDERLAY_ON
			d = tex2D(_MainTex, input.texcoord1.xy).a * input.underlayParam.x;
			c += float4(_UnderlayColor.rgb * _UnderlayColor.a, _UnderlayColor.a) * saturate(d - input.underlayParam.y) * (1 - c.a);
			#endif

			#if UNDERLAY_INNER
			half sd = saturate(d - input.param.z);
			d = tex2D(_MainTex, input.texcoord1.xy).a * input.underlayParam.x;
			c += float4(_UnderlayColor.rgb * _UnderlayColor.a, _UnderlayColor.a) * (1 - saturate(d - input.underlayParam.y)) * sd * (1 - c.a);
			#endif

			// Alternative implementation to UnityGet2DClipping with support for softness.
			#if UNITY_UI_CLIP_RECT
			half2 m = saturate((_ClipRect.zw - _ClipRect.xy - abs(input.mask.xy)) * input.mask.zw);
			c *= m.x * m.y;
			#endif

			#if (UNDERLAY_ON | UNDERLAY_INNER)
			c *= input.texcoord1.z;
			#endif

			// UI Shapes rounded soft clip: uniform branch, so the fwidth inside is well-defined.
			// c is premultiplied, so scaling the whole color clips cleanly under this blend state.
			if (_RoundedClipRect.z > 0.0)
			{
				// inverse-shear into the mask's un-skewed frame, then match its corner style
				float2 p = input.worldPosition.xy - _RoundedClipRect.xy;
				p.x -= _RoundedClipSkew.x * p.y;
				p.y -= _RoundedClipSkew.y * p.x;
				// A tapered mask is a trapezoid, so undoing the shear is not enough - the across-edge
				// coordinate is also scaled by w, which varies along the shape. Same inverse as the main
				// shader's DesignCoord, and skipped entirely when the mask is an ordinary sheared rect.
				if (_RoundedClipSkew.z != 0.0)
				{
				    bool clipHoriz = _RoundedClipSkew.w < 0.5;
				    float clipSlide = clipHoriz ? p.y : p.x;
				    float clipHalfU = max(clipHoriz ? _RoundedClipRect.z : _RoundedClipRect.w, 0.0001);
				    float clipW = 1.0 + _RoundedClipSkew.z * clipSlide / clipHalfU;
				    // guarded like DesignCoord: this runs on fragments OUTSIDE the mask rect too, where the
				    // denominator really can reach zero, and an unguarded divide there is a NaN seam
				    clipW = (clipW < 0.0 ? -1.0 : 1.0) * max(abs(clipW), 0.02);
				    if (clipHoriz) p.x /= clipW; else p.y /= clipW;
				}
				float4 radii = min(_RoundedClipRadii, min(_RoundedClipRect.z, _RoundedClipRect.w));
				float dc = ClipShapeSDF(p, _RoundedClipRect.zw, radii);
				c *= min(saturate(0.5 - dc / max(fwidth(dc), 0.0001)),
				         ClipSoftnessFade(p, _RoundedClipRect.zw));
			}

			#if UNITY_UI_ALPHACLIP
			clip(c.a - 0.001);
			#endif

			return c;
		}
		ENDCG
	}
}

CustomEditor "TMPro.EditorUtilities.TMP_SDFShaderGUI"
}
