vec2 flowTexel(ivec2 cell)
{
    ivec2 q=cell&63;
    return effects.values[24576+q.y*64+q.x].xy;
}

vec2 flowMap(vec2 uv)
{
    if (!enabled(F_FlowMap)) return vec2(0);
    vec2 grid=fract(uv)*64.0;
    ivec2 p=ivec2(grid);
    vec2 f=fract(grid);
    return mix(mix(flowTexel(p),flowTexel(p+ivec2(1,0)),f.x),
               mix(flowTexel(p+ivec2(0,1)),flowTexel(p+1),f.x),f.y);
}

vec3 fieldTexel(ivec3 cell)
{
    ivec3 q=cell&15;
    return effects.values[28672+q.x+16*q.y+256*q.z].xyz;
}

vec3 fieldSlice(ivec3 p,vec2 f)
{
    return mix(mix(fieldTexel(p),fieldTexel(p+ivec3(1,0,0)),f.x),
               mix(fieldTexel(p+ivec3(0,1,0)),fieldTexel(p+ivec3(1,1,0)),f.x),f.y);
}

vec3 vectorField(vec3 uvw)
{
    if (!enabled(F_VectorField)) return vec3(0);
    vec3 grid=fract(uvw)*16.0;
    ivec3 p=ivec3(grid);
    vec3 f=fract(grid);
    return mix(fieldSlice(p,f.xy),fieldSlice(p+ivec3(0,0,1),f.xy),f.z)*scene.particles.w;
}
