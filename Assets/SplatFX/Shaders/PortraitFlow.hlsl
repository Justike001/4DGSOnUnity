// The projection is calibrated to the clean portrait in 4dgs_test_qyh.
// Share the phase field between the album, particles and the 4DGS view.
float2 portraitUV(float3 local)
{
    return clamp(float2(.49-local.x/.986, (local.y-.285)/1.75),.018,.982);
}
float portraitOrder(float2 uv, float2 origin)
{
    return saturate(.54*length((uv-origin)*float2(.563,1))+.65*(1-uv.y));
}
float portraitCoverage(float order, float clock, float stagger, float flight, float weight)
{
    float arrival=lerp(flight+order*stagger,stagger+.32+.78+.20*order,weight);
    return smoothstep(arrival-.05,arrival+.39,clock);
}
