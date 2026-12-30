// Shared by the runtime page cache and direct material evaluation.
vec4 groundCover(vec2 xz, float coverage)
{
    vec3 grass = mix(vec3(0.055,0.124,0.026),vec3(0.41,0.326,0.069),fbm(xz*0.42));
    if (!beaconEnabled()) return vec4(grass,0);
    float d = abs(xz.x+12.25-1.96*sin((xz.y+17.0)*0.49));
    float path = 1.0-smoothstep(0.25,1.1,d+noise2(xz*2.0)*0.52);
    path *= smoothstep(-18.0,-16.0,xz.y)*(1.0-smoothstep(-11.0,-9.0,xz.y))*coverage;
    vec3 earth = vec3(0.45,0.31,0.163)*mix(0.6,1.25,noise2(xz*1.7));
    return vec4(mix(grass,earth,path),path);
}
