#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "shadow.glsl"
layout(local_size_x=8,local_size_y=8) in;
vec3 fresnel(vec3 f0, float nDotV)
{
    return f0+(1.0-f0)*pow(1.0-saturate(nDotV),5.0);
}

vec3 brdf(vec3 n, vec3 l, vec3 v, vec3 color, float roughness, float metal)
{
    vec3 h = normalize(v+l);
    float nl = saturate(dot(n,l)), nv = max(0.001,dot(n,v)), nh = saturate(dot(n,h));
    float a = roughness*roughness;
    float a2 = a*a;
    float d = nh*nh*(a2-1.0)+1.0;
    float D = a2/max(0.000001,PI*d*d);
    float V = 0.5/max(0.0001,nl*sqrt(nv*nv*(1.0-a2)+a2)+nv*sqrt(nl*nl*(1.0-a2)+a2));
    vec3 F = fresnel(mix(vec3(0.04),color,metal),dot(v,h));
    return ((1.0-F)*(1.0-metal)*color/PI + D*V*F)*nl;
}

vec3 irradiance(vec3 n)
{
    vec3 tangent = normalize(cross(n, abs(n.y)>0.95 ? vec3(1,0,0) : vec3(0,1,0)));
    vec3 bitangent = cross(n,tangent);
    vec3 irradiance = vec3(0);
    for (int i=0;i<12;i++)
    {
        vec2 t = diskOffset(i,12,0.0);
        vec3 l = tangent*t.x+bitangent*t.y+n*sqrt(max(0.0,1.0-dot(t,t)));
        irradiance += min(vec3(2.4),skyLookup(l));
    }
    return irradiance/12.0;
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec2 uv = (vec2(p)+0.5)/scene.size.xy;
    vec3 ray = rayAt(uv);
    float z = texelFetch(depthMap,p,0).r;
    int view = int(scene.counts.y);
    vec3 light = scene.sun.y<0.0 ? -scene.sun.xyz : scene.sun.xyz;
    vec3 result;
    float dist = 6000.0;
    if (z==1.0)
    {
        float mu = dot(ray,light);
        result = skyLookup(ray);
        float disc = smoothstep(0.999905,0.999932,mu);
        result += keyLight() * (disc*12.0 + 0.42*pow(max(0.0,mu),1300.0));
        if (scene.sun.y<0.0)
        {
            vec2 star = ray.xz * 1050.0;
            result += smoothstep(0.9991,1.0,hash(floor(star))) * (1.0-smoothstep(0.0,0.36,length(fract(star)-0.5)));
        }
        if (view!=0) result = vec3(0);
    }
    else
    {
        vec3 x = worldAt(uv,z);
        dist = length(x-scene.eyeTime.xyz);
        vec4 a = texelFetch(colorMap,p,0);
        vec4 n = texelFetch(normalMap,p,0);
        vec3 normal = normalize(n.xyz);
        int layer = cascade(x);
        float shadow = scene.lighting.y==3.0 && dist<84.0 ?
            imageLoad(fogColor,p).r : sampleShadow(x,normal,light,layer,vec2(p));
        result = brdf(normal,light,-ray,a.rgb,a.a,n.w)*keyLight()*shadow;
        if ((int(scene.lighting.w)&2)!=0)
        {
            vec3 incoming = irradiance(normal);
            vec3 specular = mix(skyLookup(reflect(ray,normal)),incoming,a.a*a.a);
            vec3 F = fresnel(mix(vec3(0.04),a.rgb,n.a),dot(normal,-ray));
            result += (1.0-n.a)*a.rgb*incoming*(1.0-F)+specular*F*(1.0-0.68*a.a);
        }
        if (x.y < scene.sea.x)
        {
            // Sunlight on the seabed has already crossed the air/water boundary.
            // Keep the specular reflection on the free surface instead of repeating it underwater.
            float lightPath = (scene.sea.x-x.y)/max(0.2,light.y);
            vec3 attenuation = exp(-vec3(0.29,0.12,0.082)*lightPath);
            vec2 caustic = x.xz*2.05+scene.eyeTime.w*0.63;
            float focus = 1.0+1.4*pow(1.0-abs(noise2(caustic)*2.0-1.0),8.0);
            result = a.rgb*attenuation*(vec3(0.08,0.16,0.18)+keyLight()*max(0.0,dot(normal,light))*shadow*focus/PI);
        }
        if (a.r>1.2) result = a.rgb * 3.0;
        if (n.w<0.0) result = a.rgb;
        vec3 toLamp = vec3(-10,18.87,-18)-scene.origin.xyz-x;
        result += vec3(13,6,2)*a.rgb*max(0.0,dot(normal,normalize(toLamp)))/(1.0+dot(toLamp,toLamp));
        if (view==1 || view==11) result = a.rgb;
        if (view==2) result = normal*0.5+0.5;
        if (view==3) result = vec3(a.a);
        if (view==4) result = vec3(1.0-exp(-dist/65.0));
        if (view==5) result = vec3(0.5+texelFetch(motionMap,p,0).xy*25.0,0.5);
        if (view==6) result = vec3(pow(pyramid.z[addressOf(4u,uv)],550.0));
        if (view==7) result = (layer<0 ? vec3(0.2) : vec3(layer==0,layer==1,layer==2))*(0.23+0.74*shadow);
    }
    imageStore(directColor,p,vec4(result,dist));
}
