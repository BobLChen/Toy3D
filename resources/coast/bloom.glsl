ivec2 glowExtent(int level)
{
    int scale=4<<level;
    return (ivec2(scene.size.zw)+scale-1)/scale;
}

int glowIndex(ivec2 pixel,int level)
{
    int offset=131072;
    for (int i=0;i<level;i++)
    {
        ivec2 extent=glowExtent(i);
        offset+=extent.x*extent.y;
    }
    ivec2 size=glowExtent(level);
    ivec2 p=clamp(pixel,ivec2(0),size-1);
    return offset+p.y*size.x+p.x;
}

vec3 bloomRead(ivec2 p,int layer) { return simulation.values[glowIndex(p,layer)].rgb; }

vec3 bloomLinear(vec2 p,int layer)
{
    vec2 f=fract(p);
    ivec2 q=ivec2(floor(p));
    return mix(mix(bloomRead(q,layer),bloomRead(q+ivec2(1,0),layer),f.x),
        mix(bloomRead(q+ivec2(0,1),layer),bloomRead(q+1,layer),f.x),f.y);
}
