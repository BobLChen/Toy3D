vec3 prefiltered(vec3 r, int level)
{
    return level==0 ? skyLookup(r) : environmentAt(r,128+32*level,ivec2(64,32));
}

vec2 dfgAt(ivec2 p)
{
    return imageLoad(environmentMap,ivec2(64,128)+clamp(p,ivec2(0),ivec2(63))).rg;
}

// Use the same split-sum specular lobe for shading and for replacement by screen hits.
vec3 environmentSpecular(vec3 r, vec3 f0, float nv, float roughness, out vec3 weight)
{
    vec2 uv=vec2(nv,roughness)*64.0-0.5;
    ivec2 p=ivec2(floor(uv));
    vec2 f=fract(uv);
    vec2 dfg=mix(mix(dfgAt(p),dfgAt(p+ivec2(1,0)),f.x),
                 mix(dfgAt(p+ivec2(0,1)),dfgAt(p+1),f.x),f.y);
    weight=clamp(f0*dfg.x+dfg.y,0.0,1.0);
    float level=roughness*5.0;
    int l=int(floor(level));
    vec3 radiance=prefiltered(r,l);
    if (l<5 && fract(level)>0.0) radiance=mix(radiance,prefiltered(r,l+1),fract(level));
    return radiance*weight;
}
