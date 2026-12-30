#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "field.glsl"
layout(local_size_x=8,local_size_y=8) in;

// 128x128 smoke sheet. Two velocity/dye grids, followed by two pressure/divergence grids.
int indexAt(ivec2 p) { p=clamp(p,ivec2(0),ivec2(127)); return p.x+p.y*128; }
vec4 cell(int grid,ivec2 p) { return simulation.values[grid*16384+indexAt(p)]; }
float pressureAt(int grid,ivec2 p) { return cell(grid,clamp(p,ivec2(1),ivec2(126))).x; }

vec4 advect(vec2 p)
{
    ivec2 q = ivec2(floor(p));
    vec2 t = fract(p);
    return mix(mix(cell(0,q),cell(0,q+ivec2(1,0)),t.x),mix(cell(0,q+ivec2(0,1)),cell(0,q+1),t.x),t.y);
}

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    int pass=int(cmd.value.x);
    int index=indexAt(p);
    ivec2 dx=ivec2(1,0),dy=ivec2(0,1);
    if (pass==0)
    {
        float dt = scene.origin.w;
        bool reset=(int(scene.simulation.w)&2)!=0;
        vec2 velocity=reset ? vec2(0) : cell(0,p).xy;
        vec4 flow=reset ? vec4(0) : advect(vec2(p)-velocity*dt);
        vec2 offset=vec2(p)-vec2(32,3);
        float inject=exp(-dot(offset,offset)/22.0);
        vec2 field=flowMap(vec2(p)/64.0)+vectorField(vec3(vec2(p)/128.0,scene.eyeTime.w*0.03125)).xy;
        vec2 windVelocity=vec2(scene.wind.x*9.0,12.0+flow.w*26.0)+field*11.0;
        flow.xy=mix(flow.xy,windVelocity,1.0-exp(-dt*3.0));
        flow.zw=flow.zw*exp(-dt*vec2(0.43,0.79))+vec2(inject*dt*13.0);
        flow.zw=min(flow.zw,vec2(1));
        if (reset)
        {
            float distanceToPlume = abs(offset.x-offset.y*scene.wind.x*0.27-3.0*sin(offset.y*0.14));
            float seed=exp(-distanceToPlume/(4.0+offset.y*0.09)-abs(offset.y)/42.0);
            flow=vec4(windVelocity,seed,seed);
        }
        if (p.y==0 || p.x==0 || p.x==127 || p.y==127) flow=vec4(0);
        if (p.x==126) flow.x=0;
        if (p.y==126) flow.y=0;
        simulation.values[16384+index]=flow;
    }
    else if (pass==1)
    {
        // Match backward divergence to the forward pressure gradient on cell faces.
        float divergence=cell(1,p).x-cell(1,p-dx).x+cell(1,p).y-cell(1,p-dy).y;
        simulation.values[32768+index]=vec4(0,divergence,0,0);
    }
    else if (pass<34)
    {
        int src=2+(pass&1);
        float divergence=cell(src,p).y;
        float pressure=0.25*(pressureAt(src,p-dx)+pressureAt(src,p+dx)+pressureAt(src,p-dy)+pressureAt(src,p+dy)-divergence);
        simulation.values[(5-src)*16384+index]=vec4(pressure,divergence,0,0);
    }
    else
    {
        vec4 flow=cell(1,p);
        flow.xy-=vec2(pressureAt(2,p+dx),pressureAt(2,p+dy))-pressureAt(2,p);
        if (p.y==0 || p.x==0 || p.x==127 || p.y==127) flow=vec4(0);
        simulation.values[index]=flow;
    }
}
