// Shared threshold for the disappearing surface and each spark's launch.
float memoryHash(float2 p)
{
    float3 v = frac(p.xyx * float3(.1031, .1030, .0973));
    v += dot(v, v.yzx + 33.33);
    return frac((v.x + v.y) * v.z);
}
float grain(float2 p)
{
    float2 f = frac(p), g = floor(p);
    f = f*f*(3-2*f);
    return lerp(lerp(memoryHash(g), memoryHash(g+float2(1,0)), f.x),
                lerp(memoryHash(g+float2(0,1)), memoryHash(g+1), f.x), f.y);
}
float launchOrder(float2 uv)
{
    float2 p = uv*float2(5,9);
    float a = grain(p + grain(p*1.78)*1.6);
    float b = grain(p*4.2+a*2);
    return saturate(.72*(1-uv.y)+.16*uv.x+.055+.23*(a-.5)+.13*(b-.5)+.055*(grain(p*19)-.5));
}
