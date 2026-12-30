// Synthesize a midpoint from two completed HDR frames. Reproject both endpoints
// into the midpoint, refine moving surfaces by a local luminance search and reject disocclusions.
bool insideFrame(vec2 p)
{
    return all(greaterThanEqual(p,vec2(0))) && all(lessThanEqual(p,vec2(1)));
}

// On a depth discontinuity the center motion often belongs to the stationary background.
// Accept a nearer surface only if its motion lands on that surface at BOTH endpoints.
vec4 disocclusion(vec2 uv, bool current, vec4 a, vec4 b)
{
    float front = min(a.a,b.a);
    const vec2 directions[8]=vec2[8](vec2(1,0),vec2(-1,0),vec2(0,1),vec2(0,-1),
        vec2(1,1),vec2(-1,1),vec2(1,-1),vec2(-1,-1));
    for (int radius=2;radius<=64;radius*=2)
    for (int i=0;i<8;i++)
    {
        vec2 probe=uv+directions[i]*float(radius)/scene.size.zw;
        if (!insideFrame(probe)) continue;
        vec2 v=textureLod(motionMap,probe,0).xy;
        vec2 offset=v*0.5;
        if (max(abs(v.x)*scene.size.z,abs(v.y)*scene.size.w)<1.0 ||
            !insideFrame(uv+offset) || !insideFrame(uv-offset)) continue;
        vec2 actual=textureLod(motionMap,uv-offset,0).xy;
        if (length((actual-v)*scene.size.zw)>1.5) continue;
        vec4 end=sampleHistory(uv-offset,current);
        if (end.a>front*1.12+0.2) continue;
        vec4 start=sampleHistory(uv+offset,!current);
        if (abs(start.a-end.a)<max(0.25,end.a*0.08)) return mix(start,end,0.5);
    }
    return a.a>b.a ? a : b;
}

vec4 midpoint(vec2 uv, bool current)
{
    vec2 velocity = textureLod(motionMap,uv,0).xy;
    for (int i=0;i<2;i++) velocity = textureLod(motionMap,uv-velocity*0.5,0).xy;
    vec2 offset = clamp(velocity,-0.18,0.18)*0.5;
    if (!insideFrame(uv+offset)) return sampleHistory(uv-offset,current);
    if (!insideFrame(uv-offset)) return sampleHistory(uv+offset,!current);
    vec4 a = sampleHistory(uv+offset,!current);
    vec4 b = sampleHistory(uv-offset,current);
    if (abs(a.a-b.a)>max(0.3,b.a*0.09)) return disocclusion(uv,current,a,b);
    float error = abs(dot(a.rgb-b.rgb,LUMA));
    if (error>0.026)
    {
        for (int i=0;i<8;i++)
        {
            float angle=PI*float(i)*0.25;
            vec2 trial=offset+vec2(cos(angle),sin(angle))*1.5/scene.size.zw;
            if (!insideFrame(uv+trial) || !insideFrame(uv-trial)) continue;
            vec4 u=sampleHistory(uv+trial,!current);
            vec4 v=sampleHistory(uv-trial,current);
            float score=abs(dot(u.rgb-v.rgb,LUMA))+0.015+0.1*abs(u.a-v.a)/max(v.a,0.1);
            if (score<error) { error=score; a=u; b=v; }
        }
    }
    return mix(a,b,0.5);
}
