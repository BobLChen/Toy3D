#include "shadow.glsl"
#include "ggx.glsl"

#ifdef COAST_DEFERRED_LIGHTING
// Walk a finite segment. A back-facing occluder can still cast a shadow, and
// only its front depth is available, so bound the thickness behind that layer.
float lampContact(vec3 start, vec3 toLight, float bias)
{
    float travel = length(toLight);
    if (travel <= 0.015) return 0.0;
    float limit = clamp(travel * 0.4, 0.15, 2.8);
    toLight *= min(1.0, 3.6 / travel);
    for (int i = 1; i <= 32; ++i)
    {
        float t = float(i) / 33.0;
        vec3 p = start + toLight * (t * t);
        vec4 clip = scene.vp * vec4(p, 1.0);
        if (clip.w <= 0.0 || clip.z <= 0.0 || clip.z >= clip.w) break;
        vec2 ndc = clip.xy / clip.w;
        float edge = max(abs(ndc.x), abs(ndc.y));
        if (edge >= 1.0) break;
        vec2 uv = ndc * 0.5 + 0.5;
        float depth = readZ(uv);
        if (clip.z <= depth * clip.w) continue;
        float gap = length(p - worldAt(uv, depth));
        if (gap > max(0.004, 0.5 * bias) && gap < limit)
            return (1.0 - smoothstep(0.53 * limit, limit, gap)) * (1.0 - smoothstep(0.87, 1.0, edge))
                * (1.0 - smoothstep(1.0, 3.6, min(travel, 3.6) * t * t));
    }
    return 0.0;
}
#endif

vec3 fresnel(vec3 f0, float nDotV)
{
    return f0+(1.0-f0)*pow(1.0-saturate(nDotV),5.0);
}

vec3 brdf(vec3 n, vec3 l, vec3 v, vec3 color, float roughness, float metal)
{
    float nl = saturate(dot(n,l));
    if (nl<=0.0) return vec3(0);
    if (!enabled(F_PBR)) return color * nl / PI;
    vec3 h = v+l;
    h *= inversesqrt(max(dot(h,h),1e-10));
    float nv = max(0.001,dot(n,v)), nh = saturate(dot(n,h));
    float a = max(0.002,roughness*roughness);
    float a2 = a*a;
    float d = (1.0-nh*nh)+nh*nh*a2;
    float D = a2/max(1e-12,PI*d*d);
    float V = smith(nv,nl,a2);
    vec3 F = fresnel(mix(vec3(0.04),color,metal),dot(v,h));
    return ((1.0-F)*(1.0-metal)*color/PI + D*V*F)*nl;
}

vec3 prefiltered(vec3 r, int level)
{
    return level==0 ? skyLookup(r) : environmentAt(r,128+32*level,ivec2(64,32));
}

vec2 dfgAt(ivec2 p)
{
    return imageLoad(environmentMap,ivec2(64,128)+clamp(p,ivec2(0),ivec2(63))).rg;
}

vec3 ambient(vec3 n, vec3 v, vec4 a, float metal)
{
    if ((int(scene.lighting.w)&2)==0 || metal<0.0) return vec3(0);
    vec3 diffuse = environmentAt(n,128,ivec2(64,32)) * a.rgb;
    if (!enabled(F_PBR)) return diffuse;
    float nv = saturate(dot(n,v));
    vec3 f0 = mix(vec3(0.04),a.rgb,metal);
    vec2 uv = vec2(nv,a.a)*64.0-0.5;
    ivec2 p = ivec2(floor(uv));
    vec2 f = fract(uv);
    vec2 dfg = mix(mix(dfgAt(p),dfgAt(p+ivec2(1,0)),f.x),
                    mix(dfgAt(p+ivec2(0,1)),dfgAt(p+1),f.x),f.y);
    vec3 r = reflect(-v,n);
    float level = a.a*5.0;
    int l = int(floor(level));
    vec3 specular = prefiltered(r,l);
    if (l<5 && fract(level)>0.0) specular=mix(specular,prefiltered(r,l+1),fract(level));
    vec3 specWeight = clamp(f0*dfg.x+dfg.y,0.0,1.0);
    return diffuse*(1.0-metal)*(1.0-specWeight) + specular*specWeight;
}

vec3 shade(vec3 x, vec4 a, vec4 n, vec3 light, vec3 ray, float shadow)
{
    vec3 normal = normalize(n.xyz);
    if (n.w<0.0) return a.rgb;
    vec3 result = brdf(normal,light,-ray,a.rgb,a.a,n.w)*keyLight()*shadow;
    result += ambient(normal,-ray,a,n.a);
    if (x.y < scene.sea.x && enabled(F_Underwater))
    {
        // Sunlight on the seabed has already crossed the air/water boundary.
        // Keep the specular reflection on the free surface instead of repeating it underwater.
        float lightPath = (scene.sea.x-x.y)/max(0.2,light.y);
        vec3 attenuation = exp(-scene.absorption.rgb*lightPath);
        vec2 caustic = x.xz*2.05+scene.eyeTime.w*0.63;
        float focus = 1.0+1.4*pow(1.0-abs(noise2(caustic)*2.0-1.0),8.0);
        result = a.rgb*attenuation*(vec3(0.08,0.16,0.18)+keyLight()*max(0.0,dot(normal,light))*shadow*focus/PI);
    }
#ifdef COAST_DEFERRED_LIGHTING
    uint lampMask = 0u;
    if (scene.lightCount.y > 0.0)
    {
        ivec2 pixel = ivec2(gl_GlobalInvocationID.xy);
        uvec2 mask = uvec2(imageLoad(fogColor, pixel).ba);
        lampMask = mask.x | (mask.y << 11) | (uint(imageLoad(waterColor, pixel).a) << 22);
    }
#endif
    for (int i = 0; i < int(scene.lightCount.x); ++i)
    {
        LocalLamp lamp = scene.lamps[i];
        vec3 delta = lamp.positionRange.xyz - x;
        float d2 = dot(delta, delta);
        float fraction = d2 / (lamp.positionRange.w * lamp.positionRange.w);
        if (fraction >= 1.0 || d2 <= 1e-8) continue;
        vec3 l = delta * inversesqrt(d2);
        float edge = 1.0 - fraction * fraction;
        float falloff = edge * edge / max(0.04, d2);
        if (lamp.radianceOuter.w > -1.0)
            falloff *= smoothstep(lamp.radianceOuter.w, max(lamp.radianceOuter.w+1e-5, lamp.directionInner.w),
                dot(-l, lamp.directionInner.xyz));
        if (falloff <= 0.0 || dot(normal,l) <= 0.0) continue;
#ifdef COAST_DEFERRED_LIGHTING
        if (lamp.shadow.x > 0.0)
        {
            uint slot = uint(lamp.shadow.x) - 1u;
            float occlusion = slot < 8u ? float((lampMask >> (3u * slot)) & 7u) / 7.0
                                        : float((lampMask >> (slot + 16u)) & 1u);
            falloff *= 1.0 - lamp.shadow.y * occlusion;
        }
        else if (lamp.shadow.x < 0.0)
        {
            vec3 start = x + normal * lamp.shadow.z;
            vec3 toLight = lamp.positionRange.xyz - start;
            falloff *= 1.0 - lamp.shadow.y * lampContact(start, toLight, lamp.shadow.z);
        }
#endif
        result += brdf(normal, l, -ray, a.rgb, a.a, n.w) * lamp.radianceOuter.rgb * falloff;
    }
    if (a.r>1.2) result = a.rgb * 3.0;
    if (beaconEnabled())
    {
        vec3 toLamp = vec3(-10,18.87,-18)-scene.origin.xyz-x;
        float length2=max(dot(toLamp,toLamp),1e-8);
        result += vec3(13,6,2)*a.rgb*max(0.0,dot(normal,toLamp)*inversesqrt(length2))/(1.0+length2);
    }
    return clamp(result,0.0,60000.0);
}

#ifdef FORWARD
vec3 forwardLight(vec3 point,vec4 albedo,vec4 orientation)
{
    vec3 light = scene.sun.y<0.0 ? -scene.sun.xyz : scene.sun.xyz;
    vec3 ray = viewRay(point);
    if (scene.counts.y==13.0) return albedo.rgb;
    float shadow = sampleShadow(point,normalize(orientation.xyz),light,cascade(point),floor(gl_FragCoord.xy));
    return shade(point,albedo,orientation,light,ray,shadow);
}
#endif
