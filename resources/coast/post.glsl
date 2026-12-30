#include "history.glsl"
#include "interpolate.glsl"
#include "bloom.glsl"

#include "film.glsl"

vec3 flare(vec2 uv)
{
    vec3 light = scene.sun.xyz;
    vec4 q = scene.vp * vec4(scene.eyeTime.xyz + light*1000.0,1.0);
    if (q.w <= 0.0 || light.y < 0.0) return vec3(0);
    vec2 disc = q.xy/q.w*0.5+0.5;
    float border=1.0-max(abs(disc.x*2.0-1.0),abs(disc.y*2.0-1.0));
    if (border<=0.0) return vec3(0);
    float occlusion=0.0;
    for (int y=-1;y<=1;y++)
    for (int x=-1;x<=1;x++)
    {
        vec2 p=disc+vec2(x,y)*1.5/scene.size.xy;
        if (readZ(p)==1.0)
            occlusion+=saturate(dot(pixelAt(ivec2(p*scene.size.zw),evenFrame()).rgb,LUMA)*0.1)/9.0;
    }
    occlusion*=smoothstep(0.0,0.1,border);
    vec2 scale = vec2(scene.size.z/scene.size.w,1);
    vec2 delta = (uv-disc)*scale;
    float dist = length(delta);
    float star = pow(abs(cos(6.0 * atan(delta.y,abs(delta.x)+1e-8))),22.0) * exp(-dist * 31.0);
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
    uint feature=scene.diagnostic.x;
    bool debug=feature!=0u;
    if (debug && !enabled(feature))
    {
        outputColor=vec4(0,0,0,1);
        return;
    }
    if (inspecting(F_TAA)||inspecting(F_TAAU)||inspecting(F_DLSS)||inspecting(F_FrameGeneration))
    {
        outputColor=vec4(reconstructionView(uv,s,current),1);
        return;
    }
    vec3 color=max(s.rgb,vec3(0));
    vec2 radial=uv-0.5;
    vec2 ca=radial*dot(radial,radial)*scene.post.z*0.037;
    if (scene.post.z>0.0 && cmd.value.x==0u)
    {
        color.r=sampleHistory(uv+ca,current).r;
        color.b=sampleHistory(uv-ca,current).b;
    }
    vec2 motion=scene.jitter.w==0.0 ? clamp(textureLod(motionMap,uv,0).xy,-0.05,0.05)*scene.lens.z : vec2(0);
    float coc=0.0;
    if (scene.lens.x>0.0 && scene.grading.y>0.0)
    {
        vec3 forward=vec3(scene.vp[0].w,scene.vp[1].w,scene.vp[2].w);
        float depth=s.a*dot(forward,rayAt(uv));
        float radius=scene.lens.x*scene.size.w*scene.grading.y;
        coc=clamp(radius*(1.0/scene.lens.y-1.0/max(depth,0.02)),-15.0,15.0);
    }
    if (abs(coc)>0.45 || length(motion*scene.size.zw)>0.5)
    {
        float total=1.0;
        for (int i=1;i<=18;i++)
        {
            float t=float(i)/18.0, ang=float(i)*2.399963;
            vec2 offset=motion*(t-0.5)+vec2(cos(ang),sin(ang))*sqrt(t)*abs(coc)/scene.size.zw;
            vec4 neighbor=sampleHistory(uv+offset,current);
            float relative=abs(neighbor.a-s.a)/max(s.a,0.02);
            float w=1.0-smoothstep(0.06,0.27,relative);
            if (coc<0.0 && neighbor.a>s.a) w*=0.2;
            color+=neighbor.rgb*w;
            total+=w;
        }
        color/=total;
    }
    vec3 sharpened=scene.style.y>0.0 ? limitSharpen(pixel,color,current) : color;
    vec3 correction=sharpened-color;
    vec3 glow=scene.post.y>0.0 ? scene.post.y*bloomLinear(gl_FragCoord.xy*0.25-0.5,0) : vec3(0);
    vec3 ghosts=scene.lens.w>0.0 ? scene.lens.w*flare(uv) : vec3(0);
    float vignette=1.0-saturate(scene.post.w*dot(radial,radial)*1.65);
    float exposure=exp2(scene.post.x)*metering.values[0];
    color=max(vec3(0),(sharpened+glow+ghosts)*exposure*vignette);
    vec3 mapped=filmCurve(color);
    vec3 graded=colorGrade(mapped);
    vec3 lut=lookupColor(graded);
    float edge=contour(pixel,uv,s.a,current);
    color=lut*(1.0-edge);
    float seed=mod(floor(scene.eyeTime.w*60.0),256.0);
    float grain=(hash(gl_FragCoord.xy+seed)-0.5)*scene.style.x;
    color=clamp(color+grain*sqrt(max(vec3(0),color)),0.0,1.0);
    float noise=hash(gl_FragCoord.xy)-hash(gl_FragCoord.yx+21.0);
    if (scene.options.z>0.0) color=dither(color,noise);
    if (debug)
    {
        if (inspecting(F_HDR))
        {
            float l=dot(s.rgb,LUMA);
            color=vec3(saturate(log2(max(1.0,l))/5.0),saturate(l),saturate(0.1-l)*6.0);
        }
        if (inspecting(F_ToneMapping)) color=uv.y>0.88 ? filmCurve(vec3(4.0*uv.x)) : mapped;
        if (inspecting(F_Bloom)) color=glow;
        if (inspecting(F_DepthOfField)) color=vec3(max(-coc,0.0),0,max(coc,0.0))/15.0;
        if (inspecting(F_MotionBlur)) color=vec3(abs(motion)*scene.size.zw,length(motion*scene.size.zw))/12.0;
        if (inspecting(F_ColorGrading)) color=abs(graded-mapped)*8.0;
        if (inspecting(F_LUT)) color=uv.y>0.88 ? lookupColor(vec3(uv.x,(uv.y-0.88)/0.12,0.5)) : abs(lut-graded)*8.0;
        if (inspecting(F_AutoExposure))
        {
            float bin=metering.values[4+clamp(int(uv.x*256.0),0,255)];
            color=vec3(saturate(dot(s.rgb,LUMA)*metering.values[0]));
            if (uv.y>1.0-min(0.48,bin*6.0)) color=vec3(0.03,0.8,0.47);
            if (abs((log2(metering.values[2])+12.0)/24.0-uv.x)*scene.size.z<1.5) color=vec3(1,0.43,0.03);
        }
        if (inspecting(F_LensFlare)) color=ghosts;
        if (inspecting(F_ChromaticAberration)) color=vec3(abs(ca.x),0,abs(ca.y))*300.0;
        if (inspecting(F_Vignette)) color=vec3(1.0-vignette);
        if (inspecting(F_FilmGrain)) color=vec3(0.5+grain);
        if (inspecting(F_Sharpen)) color=abs(correction)*10.0;
        if (inspecting(F_Dithering)) color=vec3(0.5+0.5*noise);
        if (inspecting(F_Outline)) color=vec3(edge);
    }
    outputColor=vec4(clamp(color,0.0,1.0),1);
}
