#include "history.glsl"
#include "interpolate.glsl"
#include "bloom.glsl"

vec3 grade(vec3 color)
{
    vec3 p = clamp(mix(vec3(dot(color,LUMA)),color,scene.style.w),0.0,1.0) * 16.0;
    ivec3 cell = min(ivec3(p),ivec3(15));
    vec3 t = p - vec3(cell);
    vec3 result = vec3(0);
    for (int i = 0; i < 8; i++)
    {
        ivec3 offset = ivec3(i&1, (i>>1)&1, i>>2);
        ivec3 q = cell + offset;
        vec3 w = mix(1.0 - t,t,vec3(offset));
        result += w.x*w.y*w.z * effects.values[q.x + q.y*17 + q.z*289].rgb;
    }
    return result;
}

vec3 glow(ivec2 pixel)
{
    vec2 p = (vec2(pixel)+0.5)*0.25-0.5;
    vec2 t = fract(p);
    ivec2 q = ivec2(floor(p));
    return mix(mix(bloomRead(q,0),bloomRead(q+ivec2(1,0),0),t.x),
               mix(bloomRead(q+ivec2(0,1),0),bloomRead(q+1,0),t.x),t.y);
}

vec3 flare(vec2 uv)
{
    vec3 light = scene.sun.xyz;
    vec4 q = scene.vp * vec4(scene.eyeTime.xyz + light*1000.0,1.0);
    if (q.w <= 0.0 || light.y < 0.0) return vec3(0);
    vec2 disc = q.xy/q.w*0.5+0.5;
    if (any(lessThan(disc,vec2(0))) || any(greaterThan(disc,vec2(1))) || readZ(disc)<1.0) return vec3(0);
    float occlusion = saturate(dot(pixelAt(ivec2(disc * scene.size.zw),evenFrame()).rgb,LUMA)*0.1);
    vec2 scale = vec2(scene.size.z/scene.size.w,1);
    vec2 delta = (uv-disc)*scale;
    float dist = length(delta);
    float star = pow(abs(cos(6.0 * atan(delta.y,delta.x))),22.0) * exp(-dist * 31.0);
    vec3 c = vec3(1,0.64,0.21) * (star + 0.9*exp(-dist*14.0));
    for (int i=1;i<=5;i++)
    {
        vec2 offset = uv - mix(disc,vec2(0.5),0.32 + float(i)*0.38);
        float r = length(offset*scale)/(0.011 + float(i*i)*0.004);
        c += (1.0-smoothstep(0.85,1.0,r)) * mix(vec3(0.09,0.2,0.19),vec3(0.34,0.14,0.09),float(i&1)) * r;
    }
    return c * occlusion;
}

void main()
{
    if (gl_HelperInvocation) return;
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec2 uv = gl_FragCoord.xy / scene.size.zw;
    bool current = evenFrame();
    vec4 s = cmd.value.x!=0u ? midpoint(uv,current) : pixelAt(pixel,current);
    if (scene.counts.y != 0.0)
    {
        outputColor = vec4(s.rgb,1);
        return;
    }
    vec3 color = s.rgb;
    vec2 radial = uv - 0.5;
    vec2 ca = radial * dot(radial,radial) * scene.post.z * 0.037;
    if (scene.post.z > 0.0 && cmd.value.x==0u)
    {
        color.r = sampleHistory(uv+ca,current).r;
        color.b = sampleHistory(uv-ca,current).b;
    }
    vec2 motion = clamp(textureLod(motionMap,uv,0).xy,-0.05,0.05)*scene.lens.z;
    float coc = min(15.0,scene.lens.x * scene.size.w * abs(1.0/scene.lens.y - 1.0/max(s.a,0.02)));
    if (coc > 0.45 || length(motion * scene.size.zw)>0.5)
    {
        float total = 1.0;
        for (int i=1;i<=14;i++)
        {
            float t = float(i)/14.0, ang = float(i)*2.399963;
            vec2 offset = motion * (t-0.5) + vec2(cos(ang),sin(ang)) * sqrt(t) * coc / scene.size.zw;
            vec4 neighbor = sampleHistory(uv+offset,current);
            float w = smoothstep(0.6,0.98,neighbor.a/max(s.a,0.001));
            color += neighbor.rgb*w;
            total += w;
        }
        color /= total;
    }
    if (scene.style.y>0.0)
    {
        vec3 blur = (pixelAt(pixel+ivec2(1,0),current).rgb+pixelAt(pixel-ivec2(1,0),current).rgb+
                     pixelAt(pixel+ivec2(0,1),current).rgb+pixelAt(pixel-ivec2(0,1),current).rgb)*0.25;
        color += clamp(s.rgb-blur,-color*0.45,color*0.45)*scene.style.y;
    }
    if (scene.post.y>0.0) color += scene.post.y*glow(pixel);
    if (scene.lens.w>0.0) color += scene.lens.w*flare(uv);
    color *= exp2(scene.post.x) * metering.values[0] * (1.0-scene.post.w*dot(radial,radial)*1.65);
    color = max(color,vec3(0));
    color = clamp((color*(2.51*color+0.03))/(color*(2.43*color+0.59)+0.14),0.0,1.0);
    if (scene.options.w>0.0) color = grade(color);
    if (scene.style.z>0.0)
    {
        float edge = max(abs(pixelAt(pixel+ivec2(1,0),current).a-s.a),abs(pixelAt(pixel+ivec2(0,1),current).a-s.a));
        color *= 1.0-scene.style.z*smoothstep(0.014,0.047,edge/max(s.a,0.01));
    }
    color += (hash(gl_FragCoord.xy + (scene.options.x==0.0 ? 0.0 : scene.jitter.z))-0.5)*scene.style.x*sqrt(max(color,vec3(0)));
    if (scene.options.z>0.0) color += (hash(gl_FragCoord.xy)-hash(gl_FragCoord.yx+21.0))/255.0;
    outputColor = vec4(clamp(color,0.0,1.0),1);
}
