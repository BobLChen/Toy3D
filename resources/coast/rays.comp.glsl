#version 460
#extension GL_GOOGLE_include_directive : require
#extension GL_EXT_ray_query : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;
layout(binding=23,std430) readonly buffer Points { vec4 vertices[]; } points;
layout(binding=24) uniform accelerationStructureEXT landscape;

bool blocked(vec3 x,vec3 dir,float distance)
{
    rayQueryEXT ray;
    rayQueryInitializeEXT(ray,landscape,gl_RayFlagsTerminateOnFirstHitEXT|gl_RayFlagsOpaqueEXT,0xff,
        x,0.007,dir,distance);
    while (rayQueryProceedEXT(ray)) {}
    return rayQueryGetIntersectionTypeEXT(ray,true)!=gl_RayQueryCommittedIntersectionNoneEXT;
}

vec3 bounce(vec3 x,vec3 dir,vec3 light)
{
    rayQueryEXT query;
    rayQueryInitializeEXT(query,landscape,gl_RayFlagsOpaqueEXT,0xff,x,0.012,dir,38.0);
    while (rayQueryProceedEXT(query)) {}
    if (rayQueryGetIntersectionTypeEXT(query,true)==gl_RayQueryCommittedIntersectionNoneEXT) return vec3(0);
    uint index=uint(rayQueryGetIntersectionPrimitiveIndexEXT(query,true))*3u;
    vec4 a=points.vertices[index];
    vec3 b=points.vertices[index+1u].xyz;
    vec3 c=points.vertices[index+2u].xyz;
    vec3 normal=normalize(cross(b-a.xyz,c-a.xyz));
    if (dot(normal,dir)>0.0) normal=-normal;
    vec3 tint=unpackUnorm4x8(uint(a.w)).rgb;
    vec3 hit=x+dir*rayQueryGetIntersectionTEXT(query,true);
    float direct=max(0.0,dot(light,normal));
    if (direct>0.0 && blocked(hit+normal*0.024,light,156.0)) direct=0.0;
    return (direct*keyLight()/PI+skyLookup(normal)*0.35)*tint;
}

mat3 basis(vec3 n)
{
    vec3 tangent=normalize(cross(n,abs(n.y)>0.94 ? vec3(1,0,0) : vec3(0,1,0)));
    return mat3(tangent,cross(n,tangent),n);
}

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec2 uv=(vec2(p)+0.5)/scene.size.xy;
    float z=texelFetch(depthMap,p,0).r;
    float visible=1.0,ao=1.0;
    vec3 indirect=vec3(0);
    if (z<1.0)
    {
        vec3 x=worldAt(uv,z);
        float dist=length(x-scene.eyeTime.xyz);
        if (dist<110.0)
        {
            vec3 n=normalize(texelFetch(normalMap,p,0).xyz);
            x+=n*max(0.021,dist*0.00045);
            vec3 light=scene.sun.y>=0.0 ? scene.sun.xyz : -scene.sun.xyz;
            float phase=hash(vec2(p)+(scene.options.x==0.0?0.0:scene.jitter.z))*2.0*PI;
            if (scene.lighting.y==3.0 && dot(n,light)>0.0)
            {
                vec3 offset=basis(light)*vec3(cos(phase),sin(phase),0)*0.009;
                visible=1.0-float(blocked(x,normalize(light+offset),160.0));
            }
            bool traceAo=scene.lighting.x==4.0;
            bool gi=(int(scene.lighting.w)&4)!=0;
            if (traceAo || gi)
            {
                mat3 normals=basis(n);
                for (int i=0;i<4;i++)
                {
                    float a=phase+float(i)*2.399963;
                    float r=(float(i)+0.5)*0.25;
                    vec3 dir=normals*vec3(sqrt(r)*vec2(cos(a),sin(a)),sqrt(1.0-r));
                    if (traceAo && blocked(x,dir,1.7)) ao-=0.25;
                    if (gi) indirect+=0.25*bounce(x,dir,light);
                }
            }
        }
    }
    // Reuse fog and water storage until the atmospheric passes overwrite them.
    imageStore(fogColor,p,vec4(visible,ao,0,1));
    imageStore(waterColor,p,vec4(indirect,1));
}
