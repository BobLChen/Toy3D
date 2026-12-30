bool evenFrame() { return (int(scene.jitter.z) & 1) == 0; }
vec4 pixelAt(ivec2 p, bool useA)
{
    p = clamp(p,ivec2(0),ivec2(scene.size.zw)-1);
    return useA ? imageLoad(historyA,p) : imageLoad(historyB,p);
}
vec4 sampleHistory(vec2 uv, bool useA)
{
    vec2 p = uv * scene.size.zw - 0.5;
    ivec2 q = ivec2(floor(p));
    vec2 t = fract(p);
    return mix(mix(pixelAt(q,useA),pixelAt(q+ivec2(1,0),useA),t.x),
               mix(pixelAt(q+ivec2(0,1),useA),pixelAt(q+1,useA),t.x), t.y);
}
