bool barycentric(vec2 p,vec2 a,vec2 b,vec2 c,vec3 invDepth,out vec3 weights,out float depth)
{
    vec2 u=b-a,v=c-a,r=p-a;
    float det=u.x*v.y-u.y*v.x;
    if (abs(det)<1e-7) return false;
    vec2 bc=vec2(r.x*v.y-r.y*v.x,u.x*r.y-u.y*r.x)/det;
    weights=vec3(1.0-bc.x-bc.y,bc);
    if (any(lessThan(weights,vec3(-0.00001)))) return false;
    if (orthographic())
    {
        depth=dot(weights,1.0/invDepth);
        return true;
    }
    weights*=invDepth;
    depth=1.0/max(dot(weights,vec3(1)),1e-9);
    weights*=depth;
    return true;
}

bool ribbonUV(uint index,vec2 pixel,out vec2 uv,out float depth)
{
    uint offset=RIBBON_BASE+3u*index;
    vec4 a=simulation.values[offset],b=simulation.values[offset+1u],q=simulation.values[offset+2u];
    vec3 w;
    if (barycentric(pixel,a.xy,a.zw,b.xy,q.xyz,w,depth)) uv=w.yz;
    else if (barycentric(pixel,b.zw,b.xy,a.zw,q.wzy,w,depth)) uv=1.0-w.yz;
    else return false;
    uv.y=(float(index%8u)+uv.y)/8.0;
    return true;
}
