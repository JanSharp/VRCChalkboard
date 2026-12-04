
#define CurveArraySize 8
#define InvalidDistance 1000000000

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

float calcDistanceToLine(float2 from, float2 to, float2 scaledUV)
{
  float2 fromTo = to - from;
  float2 fromToDir = normalize(fromTo);
  float projectedLength = clamp(dot(fromToDir, scaledUV - from), 0, length(fromTo));
  float2 closestPoint = from + fromToDir * projectedLength;
  return length(closestPoint - scaledUV);
}

float findSmallestDistanceToCurve(float4 scaledFromToArray[CurveArraySize], float2 scaledUV)
{
  float smallestDistance = InvalidDistance;

  for (int i = 0; i < CurveArraySize; i++)
  {
    float2 from = scaledFromToArray[i].xy;
    float2 to = scaledFromToArray[i].zw;
    smallestDistance = min(smallestDistance, calcDistanceToLine(from, to, scaledUV));
  }

  return smallestDistance;
}

float getStrengthAtDistance(float radius, float distance)
{
  return saturate((radius - distance) / 1.5);
}

half4 alphaBlend(half4 src, half4 dst)
{
  return half4(src.rgb * src.a, src.a) + (dst * (1 - src.a));
}

half4 getDrawnColor(half4 baseColor, half3 chalkColor, float radius, float distance)
{
  half4 color = half4(chalkColor, getStrengthAtDistance(radius, distance));
  return alphaBlend(color, baseColor);
}

half4 getErasedColor(half4 baseColor, half4 blankColor, float radius, float distance)
{
  float strength = getStrengthAtDistance(radius, distance);
  return blankColor * strength + baseColor * (1 - strength);
}
