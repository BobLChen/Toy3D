vec2 diskOffset(int i, int count, float phase)
{
    float angle = float(i)*2.399963+phase;
    return vec2(cos(angle),sin(angle))*sqrt((i+0.5)/float(count));
}

int cascade(vec3 p)
{
    for (int layer=enabled(F_CSM)?0:2;layer<3;layer++)
    {
        vec3 clip = (scene.lightVP[layer]*vec4(p,1)).xyz;
        if (max(abs(clip.x),abs(clip.y))<0.97 && clip.z>0.0 && clip.z<1.0) return layer;
    }
    return -1;
}

float filterShadow(vec3 p,vec3 n,vec3 light,int layer,vec2 pixel)
{
    if (layer<0) return 1.0;
    float texel = (layer==0 ? 48.0 : (layer==1 ? 180.0 : 760.0))/1024.0;
    ivec2 tile = ivec2(layer*1024,0);
    vec3 uvz = (scene.lightVP[layer]*vec4(p+n*texel*0.71,1)).xyz;
    vec2 pos = (uvz.xy*0.5+0.5+vec2(layer,0))*1024.0;
    float z = uvz.z-(1.0-saturate(dot(light,n))*0.74)*texel/1600.0;
    int mode = int(scene.lighting.y);
    ivec2 center = clamp(ivec2(pos),tile,tile+1023);
    if (mode==4 || ((mode==0 || mode==3) && !enabled(F_PCF))) return step(z,texelFetch(shadows,center,0).r);
    if (mode==2)
    {
        vec2 m = imageLoad(moments,center).rg;
        float variance = max(1.5e-9,m.y-m.x*m.x);
        float delta = max(0.0,z-0.5-m.x);
        return smoothstep(0.23,1.0,variance/(variance + delta*delta));
    }
    float phase = hash(pixel)*2.0*PI;
    float radius = scene.lightParameters.w;
    if (mode==1)
    {
        float blockers = 0.0;
        int count = 0;
        for (int i=0;i<12;i++)
        {
            float depth = texelFetch(shadows,clamp(ivec2(pos+diskOffset(i,12,phase)*6.5),tile,tile+1023),0).r;
            if (depth < z) { blockers += depth; count++; }
        }
        if (count==0) return 1.0;
        float penumbra = (z-blockers/float(count))*1599.0*scene.lightParameters.y;
        radius = clamp(penumbra/texel,0.89,9.0);
    }
    float visible = 0.0;
    for (int i=0;i<16;i++)
    {
        float depth = texelFetch(shadows,clamp(ivec2(pos+diskOffset(i,16,phase)*radius),tile,tile+1023),0).r;
        visible += step(z,depth);
    }
    return visible/16.0;
}

float cascadeFade(vec3 p, int layer)
{
    vec2 uv = abs((scene.lightVP[layer]*vec4(p,1)).xy);
    return smoothstep(0.80,0.97,max(uv.x,uv.y));
}

float sampleShadow(vec3 p,vec3 n,vec3 light,int layer,vec2 pixel)
{
    if (layer<0) return 1.0;
    float visibility = filterShadow(p,n,light,layer,pixel);
    float fade = cascadeFade(p,layer);
    if (fade<=0.0) return visibility;
    float next = layer<2 ? filterShadow(p,n,light,layer+1,pixel) : 1.0;
    return mix(visibility,next,fade);
}
