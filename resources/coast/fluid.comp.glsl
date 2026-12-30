#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "field.glsl"
layout(local_size_x=8,local_size_y=8) in;

// 128x128 smoke sheet. Two velocity/dye grids, followed by two pressure/divergence grids.
int indexAt(ivec2 p) { p=clamp(p,ivec2(0),ivec2(127)); return p.x+p.y*128; }
vec4 cell(int grid,ivec2 p) { return simulation.values[grid*16384+indexAt(p)]; }
float pressureAt(int grid,ivec2 p) { return cell(grid,clamp(p,ivec2(1),ivec2(126))).x; }

// The four-cell apron supplies the complete domain of dependence for four Jacobi steps.
shared float pressure[2][256];
shared float rhs[256];

void solve(int src)
{
    int lane=int(gl_LocalInvocationIndex);
    ivec2 base=ivec2(gl_WorkGroupID.xy)*8-4;
    for (int i=lane;i<256;i+=64)
    {
        vec2 pair=cell(src,base+ivec2(i%16,i/16)).xy;
        pressure[0][i]=pair.x;
        rhs[i]=pair.y;
    }
    for (int step=0;step<4;step++)
    {
        barrier();
        int bank=step&1;
        int width=14-2*step;
        for (int j=lane;j<width*width;j+=64)
        {
            ivec2 q=ivec2(j%width,j/width)+1+step;
            ivec2 at=base+q;
            int i=q.x+16*q.y;
            float sum=pressure[bank][at.x<=1?i:i-1]+pressure[bank][at.x>=126?i:i+1]
                +pressure[bank][at.y<=1?i:i-16]+pressure[bank][at.y>=126?i:i+16];
            pressure[1-bank][i]=0.25*(sum-rhs[i]);
        }
    }
    // Last iteration writes exactly one result per invocation, in local invocation order.
    int i=68+lane%8+(lane/8)*16;
    simulation.values[(5-src)*16384+indexAt(ivec2(gl_GlobalInvocationID.xy))]=vec4(pressure[0][i],rhs[i],0,0);
}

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
    else if (pass<10) solve(2+(pass&1));
    else
    {
        vec4 flow=cell(1,p);
        flow.xy-=vec2(pressureAt(2,p+dx),pressureAt(2,p+dy))-pressureAt(2,p);
        if (p.y==0 || p.x==0 || p.x==127 || p.y==127) flow=vec4(0);
        simulation.values[index]=flow;
    }
}
