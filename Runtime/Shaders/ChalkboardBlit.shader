Shader "Hidden/Chalkboard Blit"
{
  Properties
  {
    _MainTex("Main Texture", 2D) = "white" {}
    _BlankTex("Blank Texture", 2D) = "white" {}
    _Color("Color", Color) = (1, 1, 1, 1)
    _Radius("Radius", Float) = 2.5
    _FromTo("From To", Vector) = (0, 0, 0, 0)
    // _ControlPoints("Control Points", Vector) = (0, 0, 0, 0)
  }

  HLSLINCLUDE

  #include "UnityCG.cginc"

  uniform sampler2D _MainTex;
  uniform float4 _MainTex_TexelSize; // float4(1 / width, 1 / height, width, height)
  uniform sampler2D _BlankTex;
  uniform half4 _Color;
  uniform float _Radius;
  uniform float4 _FromTo;
  uniform float4 _ControlPoints;

  #include "ChalkboardLib.hlsl"

  struct InputData
  {
    float4 vertex : POSITION;
    float2 uv : TEXCOORD0;
  };

  struct Interpolator
  {
    float2 uv : TEXCOORD0;
    float4 vertex : SV_POSITION;
  };

  struct CurveInterpolator
  {
    float2 uv : TEXCOORD0;
    float4 vertex : SV_POSITION;
    float4 scaledFromToArray[CurveArraySize] : TEXCOORD1;
  };

  Interpolator vert(InputData v)
  {
    Interpolator o;
    o.vertex = UnityObjectToClipPos(v.vertex);
    o.uv = v.uv;
    return o;
  }

  CurveInterpolator curveVert(InputData v)
  {
    CurveInterpolator o;
    o.vertex = UnityObjectToClipPos(v.vertex);
    o.uv = v.uv;

    float4x2 catmullRomControlPoints = {
      getScaledPoint(_ControlPoints.xy),
      getScaledPoint(_FromTo.xy),
      getScaledPoint(_FromTo.zw),
      getScaledPoint(_ControlPoints.zw),
    };

    float4x2 bezierControlPoints = {
      catmullRomControlPoints[1],
      catmullRomControlPoints[1] + (catmullRomControlPoints[2] - catmullRomControlPoints[0]) / 6,
      catmullRomControlPoints[2] + (catmullRomControlPoints[1] - catmullRomControlPoints[3]) / 6,
      catmullRomControlPoints[2],
    };

    float4 scaledFromToArray[CurveArraySize];
    float2 prev = cubicBezier(bezierControlPoints, 0);
    for (int i = 1; i <= CurveArraySize; i++)
    {
      float t = (float)i / (float)CurveArraySize;
      float2 current = cubicBezier(bezierControlPoints, t);
      scaledFromToArray[i - 1] = float4(prev, current);
      prev = current;
    }

    o.scaledFromToArray = scaledFromToArray;

    return o;
  }

  half4 getDrawnColor(float2 uv, float distance)
  {
    return getDrawnColor(tex2D(_MainTex, uv), _Color.rgb, _Radius, distance);
  }

  half4 getErasedColor(float2 uv, float distance)
  {
    return getErasedColor(tex2D(_MainTex, uv), tex2D(_BlankTex, uv), _Radius, distance);
  }

  ENDHLSL

  SubShader
  {
    Cull Off
    ZWrite Off
    ZTest Always

    Pass
    {
      Name "Copy"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      half4 frag(Interpolator i) : SV_Target
      {
        return tex2D(_BlankTex, i.uv);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Point"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      half4 frag(Interpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = length(getScaledPoint(_FromTo.xy) - scaledUV);
        return getDrawnColor(i.uv, distance);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Erase Point"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      half4 frag(Interpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = length(getScaledPoint(_FromTo.xy) - scaledUV);
        return getErasedColor(i.uv, distance);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Line"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      half4 frag(Interpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = calcDistanceToLine(getScaledPoint(_FromTo.xy), getScaledPoint(_FromTo.zw), scaledUV);
        return getDrawnColor(i.uv, distance);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Erase Line"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      half4 frag(Interpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = calcDistanceToLine(getScaledPoint(_FromTo.xy), getScaledPoint(_FromTo.zw), scaledUV);
        return getErasedColor(i.uv, distance);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Curve"

      HLSLPROGRAM

      #pragma vertex curveVert
      #pragma fragment frag

      half4 frag(CurveInterpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = findSmallestDistanceToCurve(i.scaledFromToArray, scaledUV);
        return getDrawnColor(i.uv, distance);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Erase Curve"

      HLSLPROGRAM

      #pragma vertex curveVert
      #pragma fragment frag

      half4 frag(CurveInterpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = findSmallestDistanceToCurve(i.scaledFromToArray, scaledUV);
        return getErasedColor(i.uv, distance);
      }

      ENDHLSL
    }
  }
}
