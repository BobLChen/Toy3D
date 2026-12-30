#include "shadow.glsl"

vec3 fresnel(vec3 f0, float nDotV)
{
    return f0+(1.0-f0)*pow(1.0-saturate(nDotV),5.0);
}

vec3 brdf(vec3 n, vec3 l, vec3 v, vec3 color, float roughness, float metal)
{
    if (!enabled(F_PBR)) return color * saturate(dot(n,l)) / PI;
    vec3 h = v+l;
    h *= inversesqrt(max(dot(h,h),1e-10));
    float nl = saturate(dot(n,l)), nv = max(0.001,dot(n,v)), nh = saturate(dot(n,h));
    float a = max(0.002,roughness*roughness);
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

vec3 shade(vec3 x, vec4 a, vec4 n, vec3 light, vec3 ray, float shadow)
{
    vec3 normal = normalize(n.xyz);
    vec3 result = brdf(normal,light,-ray,a.rgb,a.a,n.w)*keyLight()*shadow;
    if ((int(scene.lighting.w)&2)!=0)
    {
        vec3 incoming = irradiance(normal);
        vec3 specular = mix(skyLookup(reflect(ray,normal)),incoming,a.a*a.a);
        vec3 F = enabled(F_PBR) ? fresnel(mix(vec3(0.04),a.rgb,n.a),dot(normal,-ray)) : vec3(0);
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
    return result;
}

#ifdef FORWARD
vec3 forwardLight(vec3 point,vec4 albedo,vec4 orientation)
{
    vec3 light = scene.sun.y<0.0 ? -scene.sun.xyz : scene.sun.xyz;
    vec3 ray = normalize(point-scene.eyeTime.xyz);
    float shadow = sampleShadow(point,normalize(orientation.xyz),light,cascade(point),floor(gl_FragCoord.xy));
    return shade(point,albedo,orientation,light,ray,shadow);
}
#endif
