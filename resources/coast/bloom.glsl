ivec2 glowExtent() { return (ivec2(scene.size.zw)+3)/4; }
int glowIndex(ivec2 pixel,int layer)
{
    ivec2 size=glowExtent();
    ivec2 p=clamp(pixel,ivec2(0),size-1);
    return 131072+size.x*(p.y+size.y*layer)+p.x;
}
vec3 bloomRead(ivec2 p,int layer) { return simulation.values[glowIndex(p,layer)].rgb; }
