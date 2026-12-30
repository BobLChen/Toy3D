#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "ggx.glsl"
layout(local_size_x=8,local_size_y=8) in;

vec2 sequence(uint i,uint count)
{
    return vec2((float(i)+0.5)/float(count),float(bitfieldReverse(i))*2.3283064365386963e-10+0.5/float(count));
}

vec2 integrateBrdf(float nv, float roughness)
{
    float alpha = roughness*roughness;
    vec3 v = vec3(sqrt(1.0-nv*nv),0,nv);
    vec2 df = vec2(0);
    for (uint i=0u; i<256u; i++)
    {
        vec3 h = ggxHalf(sequence(i,256u),alpha);
        float vh = max(dot(v,h),0.0);
        float nl = max(2.0*vh*h.z-v.z,0.0);
        if (nl>0.0)
        {
            float weight = 4.0*nl*vh*smith(nv,nl,alpha*alpha)/max(1e-6,h.z);
            float fc = pow(1.0-min(vh,1.0),5.0);
            df += vec2(1.0-fc,fc)*weight;
        }
    }
    return df/256.0;
}

// Integrate all sky texels into small solid-angle cells before the cosine convolution.
// This preserves energy from a narrow solar lobe even for normals close to the horizon.
const ivec2 radianceBase=ivec2(128,160);
const ivec2 directionBase=ivec2(192,160);
void reduceSky(ivec2 p)
{
    vec4 cell=vec4(0);
    for (int y=0;y<4;y++)
    {
        float solid=sin((float(4*p.y+y)+0.5)*(PI/128.0));
        for (int x=0;x<4;x++)
            cell+=vec4(imageLoad(environmentMap,p*4+ivec2(x,y)).rgb,1)*solid;
    }
    vec2 a=((vec2(p)+0.5)/vec2(64,32)-vec2(0.5,0))*vec2(2.0*PI,PI);
    vec3 n=vec3(sin(a.x)*sin(a.y),cos(a.y),-cos(a.x)*sin(a.y));
    imageStore(environmentMap,radianceBase+p,vec4(cell.rgb/cell.a,cell.a));
    imageStore(environmentMap,directionBase+p,vec4(n,1));
}

vec3 diffuseIrradiance(vec3 n)
{
    vec4 sum=vec4(0);
    for (int y=0;y<32;y++)
    for (int x=0;x<64;x++)
    {
        ivec2 q=ivec2(x,y);
        vec4 cell=imageLoad(environmentMap,radianceBase+q);
        vec3 l=imageLoad(environmentMap,directionBase+q).xyz;
        sum+=vec4(cell.rgb,1)*(cell.a*max(0.0,dot(n,l)));
    }
    return sum.rgb/sum.a;
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (cmd.value.x==2u) { reduceSky(p); return; }
    // The split-sum DFG is independent of the sky. Compute once for this atlas.
    if (p.x>=64)
    {
        if (p.y<64 && cmd.value.x==1u)
        {
            vec2 uv = (vec2(p-ivec2(64,0))+0.5)/64.0;
            imageStore(environmentMap,p+ivec2(0,128),vec4(integrateBrdf(uv.x,uv.y),0,1));
        }
        return;
    }
    int index = p.y/32;
    float roughness = float(index)*0.2;
    vec2 angles = ((vec2(p.x,p.y%32)+0.5)/vec2(64,32)-vec2(0.5,0))*vec2(2.0*PI,PI);
    vec3 n = vec3(sin(angles.x)*sin(angles.y),cos(angles.y),-cos(angles.x)*sin(angles.y));
    if (index==0)
    {
        imageStore(environmentMap,p+ivec2(0,128),vec4(diffuseIrradiance(n),1));
        return;
    }
    vec3 t = normalize(cross(abs(n.y)<0.999 ? vec3(0,1,0) : vec3(1,0,0),n));
    mat3 basis = mat3(t,cross(n,t),n);
    vec3 c = vec3(0);
    float total = 0;
    const uint samples=128u;
    for (uint i=0u; i<samples; i++)
    {
        vec2 uv = sequence(i,samples);
        vec3 l = reflect(vec3(0,0,-1),ggxHalf(uv,roughness*roughness));
        float w = max(l.z,0.0);
        c += skyLookup(basis*l)*w;
        total += w;
    }
    imageStore(environmentMap,ivec2(p.x,p.y+128),vec4(c/max(total,1e-6),1));
}
