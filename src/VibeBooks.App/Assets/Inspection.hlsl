// Screen-space edge filter, run after the inspection viewport has been resized.
sampler2D scene : register(s0);
float4 stepUV : register(c0);
float4 main(float2 uv : TEXCOORD) : COLOR {
    float2 x = stepUV.xy;
    float2 y = stepUV.zw;
    float4 p = tex2D(scene,uv);
    float4 u = tex2D(scene,uv-y), d = tex2D(scene,uv+y);
    float4 l = tex2D(scene,uv-x), r = tex2D(scene,uv+x);
    float4 range = max(max(u,d),max(l,r))-min(min(u,d),min(l,r));
    float contrast = max(max(range.r,range.g),max(range.b,range.a));
    float4 near = (u+d+l+r)*0.25;
    // Prefer long edges over isolated detail in lettering.
    float4 diag = (tex2D(scene,uv+x+y)+tex2D(scene,uv+x-y)+tex2D(scene,uv-x+y)+tex2D(scene,uv-x-y))*0.25;
    float4 span = abs(u-d)+abs(l-r);
    float edge = max(max(span.r,span.g),max(span.b,span.a));
    float weight = saturate((contrast-0.06)*5)*saturate(edge*5);
    // Preserve AA3 at the silhouette. On the opaque jacket, protect small print
    // and compensate for bilinear resampling without creating bright halos.
    float silhouette = saturate(range.a * 8);
    float3 detail = clamp((p.rgb - near.rgb) * 0.36, -0.045, 0.045);
    float4 sharp = float4(clamp(p.rgb + detail, 0, p.a), p.a);
    return lerp(sharp, p*0.28+near*0.48+diag*0.24, weight * silhouette);
}
