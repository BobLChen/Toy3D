vec3 ribbonSide(vec3 point,vec3 tangent)
{
    vec3 view=orthographic() ? -parallelRay() : scene.eyeTime.xyz-point;
    vec3 side=cross(view,tangent);
    if (dot(side,side)<1e-10) side=cross(view,vec3(0,1,0));
    return dot(side,side)<1e-10 ? vec3(1,0,0) : normalize(side);
}

vec3 projectCorner(vec3 at)
{
    vec4 clip=scene.vp*vec4(at,1.0);
    return vec3((0.5+0.5*clip.xy/max(0.001,clip.w))*scene.size.xy,orthographic() ? viewDistance(at) : clip.w);
}

// Adjacent segments share the same widened endpoints, including through a turn.
bool buildRibbon(uint index,vec3 a,vec3 b,float width,out vec2 minimum,out vec2 maximum)
{
    uint part=index%8u;
    uint offset=5120u+index*2u;
    vec3 prev=part==0u ? a : effects.values[offset-2u].xyz;
    vec3 next=part==7u ? b : effects.values[offset+3u].xyz;
    float taper=part==7u ? 0.0 : effects.values[offset+3u].w;
    if (scene.fx.w==0.0) { next=b; taper=0.32; }
    vec3 left=ribbonSide(a,b-prev)*(scene.emitter.w*width*0.5);
    vec3 right=ribbonSide(b,next-a)*(scene.emitter.w*taper*0.5);
    vec3 pa=projectCorner(a-left), pb=projectCorner(a+left);
    vec3 pc=projectCorner(b-right), pd=projectCorner(b+right);
    if (min(min(pa.z,pb.z),min(pc.z,pd.z))<=0.05) return false;
    minimum=min(min(pa.xy,pb.xy),min(pc.xy,pd.xy));
    maximum=max(max(pa.xy,pb.xy),max(pc.xy,pd.xy));
    uint dst=RIBBON_BASE+index*3u;
    simulation.values[dst]=vec4(pa.xy,pb.xy);
    simulation.values[dst+1u]=vec4(pc.xy,pd.xy);
    simulation.values[dst+2u]=1.0/vec4(pa.z,pb.z,pc.z,pd.z);
    return true;
}
