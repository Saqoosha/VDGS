// SPDX-License-Identifier: MIT
// Marks the pixels whose splats have already added up to opaque. It writes the near plane
// into the splat pass's own depth buffer, so the hardware rejects every later splat there.
// Splats are drawn front to back, so what is skipped would have added about 1/255 at
// most, for colours up to 1.
Shader "Hidden/Gaussian Splatting/Saturated"
{
    SubShader
    {
        Pass
        {
            ZWrite On
            ZTest Always
            Cull Off
            ColorMask 0

CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#pragma require compute
#pragma use_dxc
#include "UnityCG.cginc"

struct v2f
{
    float4 vertex : SV_POSITION;
};

v2f vert (uint vtxID : SV_VertexID)
{
    v2f o;
    float2 quadPos = float2(vtxID&1, (vtxID>>1)&1) * 4.0 - 1.0;
    o.vertex = float4(quadPos, UNITY_NEAR_CLIP_VALUE, 1);
    return o;
}

Texture2D _GaussianSplatRT;

half4 frag (v2f i) : SV_Target
{
    if (_GaussianSplatRT.Load(int3(i.vertex.xy, 0)).a < 0.996)
        discard;
    return 0;
}
ENDCG
        }
    }
}
