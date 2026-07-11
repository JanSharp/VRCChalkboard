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

  #define ArraySize 32
  #define CurveArraySize 8

  uniform sampler2D _MainTex;
  uniform float4 _MainTex_TexelSize; // float4(1 / width, 1 / height, width, height)
  uniform sampler2D _BlankTex;
  uniform half4 _Color;
  uniform float _Radius;
  uniform float4 _FromTo;
  uniform float4 _ControlPoints;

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

  float2 cubicBezier(float4x2 controlPoints, float t)
  {
    float2 a = lerp(controlPoints[0], controlPoints[1], t);
    float2 b = lerp(controlPoints[1], controlPoints[2], t);
    float2 c = lerp(controlPoints[2], controlPoints[3], t);
    float2 d = lerp(a, b, t);
    float2 e = lerp(b, c, t);
    return lerp(d, e, t);
  }

  float2 getScaledPoint(float2 uv)
  {
    float width = _MainTex_TexelSize.z;
    float height = _MainTex_TexelSize.w;
    return float2(uv.x * width, uv.y * height);
  }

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

  float calcDistanceToLine(float2 from, float2 to, float2 scaledUV)
  {
    float2 fromTo = to - from;
    float2 fromToDir = normalize(fromTo);
    float projectedLength = clamp(dot(fromToDir, scaledUV - from), 0, length(fromTo));
    float2 closestPoint = from + fromToDir * projectedLength;
    return length(closestPoint - scaledUV);
  }

  float findSmallestDistance(float4 fromToArray[ArraySize], float2 scaledUV)
  {
    float smallestDistance = 1000000000;

    for (int i = 0; i < ArraySize; i++)
    {
      float2 from = getScaledPoint(fromToArray[i].xy);
      if (from.x < 0)
        break;
      float2 to = getScaledPoint(fromToArray[i].zw);
      smallestDistance = min(smallestDistance, calcDistanceToLine(from, to, scaledUV));
    }

    return smallestDistance;
  }

  float findSmallestDistanceToCurve(float4 scaledFromToArray[CurveArraySize], float2 scaledUV)
  {
    float smallestDistance = 1000000000;

    for (int i = 0; i < CurveArraySize; i++)
    {
      float2 from = scaledFromToArray[i].xy;
      float2 to = scaledFromToArray[i].zw;
      smallestDistance = min(smallestDistance, calcDistanceToLine(from, to, scaledUV));
    }

    return smallestDistance;
  }

  float getStrengthAtDistance(float distance)
  {
    return saturate((_Radius - distance) / 1.5);
  }

  half4 alphaBlend(half4 src, half4 dst)
  {
    return half4(src.rgb * src.a, src.a) + (dst * (1 - src.a));
  }

  half4 getDrawnColor(float2 uv, float distance)
  {
    half4 color = half4(_Color.rgb, getStrengthAtDistance(distance));
    return alphaBlend(color, tex2D(_MainTex, uv));
  }

  half4 getErasedColor(float2 uv, float distance)
  {
    float strength = getStrengthAtDistance(distance);
    half4 blank = tex2D(_BlankTex, uv);
    half4 dst = tex2D(_MainTex, uv);
    return blank * strength + dst * (1 - strength);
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
      Name "Lines"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      uniform float4 _FromToArray[ArraySize];

      half4 frag(Interpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = findSmallestDistance(_FromToArray, scaledUV);
        return getDrawnColor(i.uv, distance);
      }

      ENDHLSL
    }

    Pass
    {
      Name "Erase Lines"

      HLSLPROGRAM

      #pragma vertex vert
      #pragma fragment frag

      uniform float4 _FromToArray[ArraySize];

      half4 frag(Interpolator i) : SV_Target
      {
        float2 scaledUV = getScaledPoint(i.uv);
        float distance = findSmallestDistance(_FromToArray, scaledUV);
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
