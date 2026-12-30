// Rows are passes, columns are earlier producers. The diagonal encodes the executing stage.
vec3 graphView(vec2 uv)
{
    float count = float(scene.diagnostic.w);
    vec2 q = uv * count;
    uvec2 cell = min(uvec2(q),uvec2(scene.diagnostic.w-1u));
    uvec4 row = scene.passes[cell.y];
    if (min(fract(q.x),fract(q.y)) < 0.045) return vec3(0.035);
    if (cell.x==cell.y)
        return row.y==0u ? vec3(0.6) : row.y==1u ? vec3(0.18,0.82,0.38) :
               row.y==2u ? vec3(0.12,0.47,1) : vec3(1,0.45,0.09);
    if ((row.x & (1u << cell.x)) != 0u) return vec3(0.12,0.8,0.91);
    return vec3(0.009,0.017,0.031);
}

// Each row is an indirect command. Bar length is logarithmic in instance count.
vec3 commandView(vec2 uv)
{
    uint group = min(12u,uint(uv.y*13.0));
    float value = log2(1.0+float(draws.values[group*8u+1u]))/16.0;
    vec3 activeColor = enabled(F_GPUDriven) ? vec3(0.16,0.73,1) : vec3(0.9,0.36,0.09);
    if (group>=6u && group<12u) activeColor *= vec3(0.51,1,0.51);
    if (fract(uv.y*13.0)>0.90) return vec3(0.01);
    return uv.x < value ? activeColor : vec3(0.035,0.052,0.067);
}

vec3 visibilityMap(vec2 uv)
{
    vec2 pos = (uv-0.5)*scene.size.xy/min(scene.size.x,scene.size.y);
    if (any(greaterThanEqual(abs(pos),vec2(0.5)))) return vec3(0.009);
    uvec2 cell = min(uvec2((pos+0.5)*256.0),uvec2(255));
    uint code = draws.values[DEBUG_MAP+cell.x+cell.y*256u];
    if (length(pos)<0.008) return vec3(1);
    if (code==1u) return vec3(0.14,0.78,0.42);
    if (code==2u) return inspecting(F_FrustumCulling) ? vec3(0.96,0.21,0.12) : vec3(0.09);
    if (code==3u) return inspecting(F_OcclusionCulling) ? vec3(1,0.48,0.035) : vec3(0.28,0.50,0.69);
    return (cell.x%32u==0u || cell.y%32u==0u) ? vec3(0.062) : vec3(0.013,0.021,0.032);
}
