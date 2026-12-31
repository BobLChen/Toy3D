#version 460
#extension GL_GOOGLE_include_directive : require
#extension GL_EXT_ray_query : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;
layout(binding=23,std430) readonly buffer Points { vec4 vertices[]; } points;
layout(binding=24) uniform accelerationStructureEXT landscape;

int materialOffset(int id)
{
    return points.vertices.length()-int(scene.raySettings.x)+2*(id-1);
}
uint maskFlags()
{
    return scene.wind.w>0.0 || scene.fieldParameters.z>0.0 ? gl_RayFlagsNoOpaqueEXT : gl_RayFlagsOpaqueEXT;
}
bool retain(uint triangle,vec3 point)
{
    int id=int(points.vertices[3u*triangle+1u].w);
    float threshold=id>0 ? points.vertices[materialOffset(id)].w : (id<0 ? scene.wind.w : 0.0);
    return threshold==0.0 || !removed(dissolveMask(point+scene.origin.xyz),threshold);
}

bool blocked(vec3 x,vec3 dir,float distance)
{
    rayQueryEXT ray;
    rayQueryInitializeEXT(ray,landscape,gl_RayFlagsTerminateOnFirstHitEXT|maskFlags(),0xff,
        x,0.007,dir,distance);
    while (rayQueryProceedEXT(ray))
        if (retain(uint(rayQueryGetIntersectionPrimitiveIndexEXT(ray,false)),x+dir*rayQueryGetIntersectionTEXT(ray,false)))
            rayQueryConfirmIntersectionEXT(ray);
    return rayQueryGetIntersectionTypeEXT(ray,true)!=gl_RayQueryCommittedIntersectionNoneEXT;
}

mat3 basis(vec3 n)
{
    vec3 tangent=normalize(cross(n,abs(n.y)>0.94 ? vec3(1,0,0) : vec3(0,1,0)));
    return mat3(tangent,cross(n,tangent),n);
}

uint localOcclusion(vec3 x, vec3 n)
{
    uint mask = 0u;
    int remaining = int(scene.lightCount.y);
    for (int i = 0; i < int(scene.lightCount.x) && remaining > 0; ++i)
    {
        LocalLamp lamp = scene.lamps[i];
        if (lamp.shadow.x <= 0.0) continue;
        --remaining;
        vec3 d = lamp.positionRange.xyz - x;
        float d2 = dot(d, d);
        if (d2 >= lamp.positionRange.w * lamp.positionRange.w || dot(d,n) <= 0.0) continue;
        if (lamp.radianceOuter.w > -1.0 && dot(-normalize(d), lamp.directionInner.xyz) <= lamp.radianceOuter.w) continue;
        vec3 start = x + n * lamp.shadow.z;
        d = lamp.positionRange.xyz - start;
        float distance = length(d);
        if (distance <= 0.015) continue;
        vec3 axis = d / distance;
        uint slot = uint(lamp.shadow.x) - 1u;
        bool center = blocked(start, axis, distance - 0.007);
        if (slot >= 8u)
        {
            if (center) mask |= 1u << (16u + slot);
            continue;
        }
        uint count = center ? 7u : 0u;
        if (lamp.shadow.w > 0.0)
        {
            count = center ? 1u : 0u;
            mat3 disk = basis(axis);
            float phase = hash(vec2(gl_GlobalInvocationID.xy)) * 2.0 * PI;
            for (int j = 0; j < 6; ++j)
            {
                float angle = phase + float(j) * 2.399963;
                float radius = sqrt((float(j) + 1.0) / 7.0) * lamp.shadow.w;
                vec3 sampleDir = d + disk * vec3(cos(angle), sin(angle), 0.0) * radius;
                float range = length(sampleDir);
                if (blocked(start, sampleDir / range, range - 0.007)) ++count;
            }
        }
        mask |= count << (3u * slot);
    }
    return mask;
}

vec3 bounce(vec3 x,vec3 dir,vec3 light,vec2 seed)
{
    vec3 radiance=vec3(0), weight=vec3(1);
    for (int i=0;i<int(scene.lightParameters.z);i++)
    {
        rayQueryEXT query;
        rayQueryInitializeEXT(query,landscape,maskFlags(),0xff,x,0.012,dir,38.0);
        while (rayQueryProceedEXT(query))
            if (retain(uint(rayQueryGetIntersectionPrimitiveIndexEXT(query,false)),x+dir*rayQueryGetIntersectionTEXT(query,false)))
                rayQueryConfirmIntersectionEXT(query);
        if (rayQueryGetIntersectionTypeEXT(query,true)==gl_RayQueryCommittedIntersectionNoneEXT) break;
        uint index=uint(rayQueryGetIntersectionPrimitiveIndexEXT(query,true))*3u;
        vec4 a=points.vertices[index];
        vec3 b=points.vertices[index+1u].xyz;
        vec3 c=points.vertices[index+2u].xyz;
        vec3 n=cross(b-a.xyz,c-a.xyz);
        if (dot(n,n)<1e-16) break;
        n=normalize(n);
        if (dot(n,dir)>0.0) n=-n;
        x+=dir*rayQueryGetIntersectionTEXT(query,true)+n*0.018;
        int id=int(points.vertices[index+1u].w);
        if (id>0)
        {
            int base=materialOffset(id);
            vec3 albedo=points.vertices[base].rgb;
            vec4 emission=points.vertices[base+1];
            radiance+=weight*emission.rgb*albedo;
            if (any(greaterThan(emission.rgb,vec3(0)))) break;
            weight*=albedo*(1.0-emission.w);
        }
        else weight*=unpackUnorm4x8(uint(a.w)).rgb;
        float direct=max(0.0,dot(light,n));
        if (direct>0.0 && blocked(x,light,156.0)) direct=0.0;
        radiance+=weight*(direct*keyLight()/PI);
        if ((int(scene.lighting.w)&2)!=0)
            radiance+=weight*environmentAt(n,128,ivec2(64,32));
        if (max(weight.x,max(weight.y,weight.z))<0.003) break;
        if (i+1==int(scene.lightParameters.z)) break;
        seed+=vec2(51.71,9.59);
        float r=hash(seed), phi=2.0*PI*hash(seed.yx+2.47);
        dir=basis(n)*vec3(sqrt(r)*vec2(cos(phi),sin(phi)),sqrt(1.0-r));
    }
    return radiance;
}

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec2 uv=(vec2(p)+0.5)/scene.size.xy;
    float z=texelFetch(depthMap,p,0).r;
    float visible=1.0,ao=1.0;
    uint lampMask=0u;
    vec3 indirect=vec3(0);
    if (z<1.0)
    {
        vec3 x=worldAt(uv,z);
        float dist=viewDistance(x);
        if (scene.lightCount.y>0.0) lampMask=localOcclusion(x,normalize(texelFetch(normalMap,p,0).xyz));
        // Beyond the blended shadow radius only AO and diffuse bounces consume ray results.
        if (dist<110.0)
        {
            vec3 n=normalize(texelFetch(normalMap,p,0).xyz);
            x+=n*max(0.021,dist*0.00045);
            vec3 light=scene.sun.y>=0.0 ? scene.sun.xyz : -scene.sun.xyz;
            // Stratify adjacent rays and rotate the sequence only during temporal reconstruction.
            float frame=scene.options.x==0.0 ? 0.0 : mod(scene.jitter.z,64.0);
            float sequence=fract(52.982*fract(dot(vec2(p),vec2(0.06711056,0.00583715))));
            float phase=fract(sequence+frame*0.618034+0.12*hash(vec2(p)))*2.0*PI;
            if (scene.lighting.y==3.0 && (dist<84.0 || inspecting(F_RayTracing)) && dot(n,light)>0.0)
            {
                mat3 sunBasis=basis(light);
                for (int i=0;i<4;i++)
                {
                    float angle=phase+float(i)*2.399963;
                    float radius=sqrt((float(i)+0.5)*0.25)*scene.lightParameters.y;
                    vec3 offset=sunBasis*vec3(cos(angle),sin(angle),0)*radius;
                    if (blocked(x,normalize(light+offset),160.0)) visible-=0.25;
                }
            }
            bool traceAo=scene.lighting.x==4.0;
            bool gi=(int(scene.lighting.w)&4)!=0;
            if (traceAo || gi)
            {
                mat3 normals=basis(n);
                if (traceAo)
                {
                    int samples=int(scene.raySettings.y);
                    int covered=0;
                    for (int i=0;i<samples;i++)
                    {
                        float a=phase+float(i)*2.399963;
                        float r=(float(i)+0.5)/float(samples);
                        vec3 dir=normals*vec3(sqrt(r)*vec2(cos(a),sin(a)),sqrt(1.0-r));
                        if (blocked(x,dir,scene.lightParameters.x)) covered++;
                    }
                    ao=1.0-float(covered)/float(samples);
                }
                if (gi)
                {
                    // An independent radial scramble avoids beats with the angular sequence on flat walls.
                    float radial=fract(hash(vec2(p)+63.91)+frame*0.414214);
                    for (int i=0;i<4;i++)
                    {
                        float a=phase+float(i)*2.399963;
                        float r=(float(i)+radial)*0.25;
                        vec3 dir=normals*vec3(sqrt(r)*vec2(cos(a),sin(a)),sqrt(1.0-r));
                        indirect+=0.25*bounce(x,dir,light,vec2(p)+a);
                    }
                }
            }
            float fade=smoothstep(90.0,110.0,dist);
            ao=mix(ao,1.0,fade);
            indirect*=1.0-fade;
        }
    }
    // Reuse fog and water storage until the atmospheric passes overwrite them.
    // Three FP16 channels store 11 + 11 + 10 integer bits exactly. Slots 0..7
    // encode coverage in sevenths. Slots 8..15 store one hard-shadow bit each.
    imageStore(fogColor,p,vec4(visible,ao,float(lampMask & 2047u),float((lampMask >> 11) & 2047u)));
    imageStore(waterColor,p,vec4(clamp(indirect,0.0,60000.0),float(lampMask >> 22)));
}
