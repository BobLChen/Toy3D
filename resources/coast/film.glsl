vec3 filmCurve(vec3 color)
{
    vec3 x=clamp(color,0.0,60000.0);
    if (!enabled(F_ToneMapping)) return min(x,vec3(1));
    return clamp((x*(2.51*x+0.03))/(x*(2.43*x+0.59)+0.14),0.0,1.0);
}

vec3 colorGrade(vec3 color)
{
    if (scene.options.w<=0.0) return color;
    float gray=dot(color,LUMA);
    vec3 adjusted=mix(vec3(gray),color,scene.style.w);
    return clamp((adjusted-0.18)*scene.film.w+0.18,0.0,1.0);
}

vec3 lookupColor(vec3 color)
{
    if (scene.grading.x<=0.0) return color;
    vec3 p=clamp(color,0.0,1.0)*16.0;
    ivec3 cell=min(ivec3(p),ivec3(15));
    vec3 t=p-vec3(cell);
    vec3 result=vec3(0);
    for (int i=0;i<8;i++)
    {
        ivec3 offset=ivec3(i&1,(i>>1)&1,i>>2);
        ivec3 q=cell+offset;
        vec3 w=mix(1.0-t,t,vec3(offset));
        result+=w.x*w.y*w.z*effects.values[q.x+q.y*17+q.z*289].rgb;
    }
    return mix(color,result,scene.grading.x);
}

float contour(ivec2 pixel,vec2 uv,float depth,bool current)
{
    if (scene.style.z<=0.0) return 0.0;
    int width=int(scene.film.z);
    vec3 center=textureLod(normalMap,uv,0).xyz;
    float edge=0;
    for (int i=0;i<4;i++)
    {
        ivec2 offset=i<2 ? ivec2(i==0?width:-width,0) : ivec2(0,i==2?width:-width);
        float delta=abs(pixelAt(pixel+offset,current).a-depth)/max(depth,0.01);
        vec3 normal=textureLod(normalMap,uv+vec2(offset)/scene.size.zw,0).xyz;
        float angle=length(normal-center);
        edge=max(edge,max(smoothstep(0.014,0.047,delta),smoothstep(0.36,0.78,angle)));
    }
    return edge*scene.style.z;
}

vec3 limitSharpen(ivec2 p,vec3 color,bool current)
{
    vec3 a=pixelAt(p+ivec2(1,0),current).rgb;
    vec3 b=pixelAt(p-ivec2(1,0),current).rgb;
    vec3 c=pixelAt(p+ivec2(0,1),current).rgb;
    vec3 d=pixelAt(p-ivec2(0,1),current).rgb;
    vec3 lo=min(color,min(min(a,b),min(c,d)));
    vec3 hi=max(color,max(max(a,b),max(c,d)));
    vec3 highPass=color-(a+b+c+d)*0.25;
    float gain=scene.style.y/(1.0+dot(hi-lo,LUMA));
    return clamp(color+gain*highPass,lo,hi);
}

// Apply triangular noise in display code values, then return linear output for the sRGB attachment.
vec3 dither(vec3 color,float noise)
{
    vec3 encoded=mix(12.92*color,1.055*pow(color,vec3(1.0/2.4))-0.055,greaterThan(color,vec3(0.0031308)));
    encoded=clamp(encoded+noise/255.0,0.0,1.0);
    return mix(encoded/12.92,pow((encoded+0.055)/1.055,vec3(2.4)),greaterThan(encoded,vec3(0.04045)));
}

vec3 reconstructionView(vec2 uv,vec4 resolved,bool current)
{
    ivec2 raw=clamp(ivec2(uv*scene.size.xy),ivec2(0),ivec2(scene.size.xy)-1);
    vec4 original=imageLoad(surfaceColor,raw);
    if (inspecting(F_FrameGeneration))
    {
        vec3 difference=abs(pixelAt(ivec2(uv*scene.size.zw),current).rgb-resolved.rgb);
        vec3 label=cmd.value.x!=0u ? vec3(1,0.48,0.05) : vec3(0.09,0.79,0.58);
        if (uv.y<0.032) return label;
        return filmCurve(resolved.rgb)*0.43+min(difference*3.0,vec3(1));
    }
    if (inspecting(F_DLSS))
    {
        if (uv.y<0.032) return cmd.value.y==1u ? vec3(0.14,1,0.34) : vec3(1,0.51,0.09);
        return uv.x<0.5 ? filmCurve(original.rgb) : filmCurve(resolved.rgb);
    }
    vec2 v=textureLod(motionMap,uv,0).xy;
    float error=dot(abs(original.rgb-resolved.rgb),LUMA);
    float rejected=1.0;
    if (scene.jitter.w==0.0 && all(greaterThanEqual(uv+v,vec2(0))) && all(lessThanEqual(uv+v,vec2(1))))
    {
        float previousDepth=sampleHistory(uv+v,!current).a;
        rejected=smoothstep(0.015,0.1,abs(previousDepth-resolved.a)/max(resolved.a,0.01));
    }
    if (inspecting(F_TAAU) && uv.x<0.5) return filmCurve(original.rgb);
    return vec3(rejected,saturate(error*4.0),saturate(length(v*scene.size.zw)/16.0));
}
