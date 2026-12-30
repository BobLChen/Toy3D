// Synthesize a midpoint from two completed HDR frames. Reproject both endpoints
// into the midpoint, refine moving surfaces by a local luminance search and reject disocclusions.
vec4 midpoint(vec2 uv, bool current)
{
    vec2 velocity = textureLod(motionMap,uv,0).xy;
    for (int i=0;i<2;i++) velocity = textureLod(motionMap,uv-velocity*0.5,0).xy;
    vec2 offset = clamp(velocity,-0.18,0.18)*0.5;
    vec4 a = sampleHistory(uv+offset,!current);
    vec4 b = sampleHistory(uv-offset,current);
    if (abs(a.a-b.a)>max(0.3,b.a*0.09)) return a.a<b.a ? a : b;
    float error = abs(dot(a.rgb-b.rgb,LUMA));
    if (error>0.026)
    {
        for (int i=0;i<8;i++)
        {
            float angle=PI*float(i)*0.25;
            vec2 trial=offset+vec2(cos(angle),sin(angle))*1.5/scene.size.zw;
            vec4 u=sampleHistory(uv+trial,!current);
            vec4 v=sampleHistory(uv-trial,current);
            float score=abs(dot(u.rgb-v.rgb,LUMA))+0.015+0.1*abs(u.a-v.a)/max(v.a,0.1);
            if (score<error) { error=score; a=u; b=v; }
        }
    }
    return mix(a,b,0.5);
}
