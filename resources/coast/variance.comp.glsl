#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;

// A group stays within one 1024-wide cascade. Load the halo once and filter in two directions.
shared float tile[14*14];
shared vec2 rows[8*14];

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    ivec2 start = ivec2((p.x/1024)*1024,0);
    ivec2 base = ivec2(gl_WorkGroupID.xy)*8-3;
    int lane=int(gl_LocalInvocationIndex);
    for (int i=lane;i<14*14;i+=64)
    {
        ivec2 q=clamp(base+ivec2(i%14,i/14),start,start+1023);
        tile[i]=texelFetch(shadows,q,0).r-0.5;
    }
    barrier();
    for (int i=lane;i<8*14;i+=64)
    {
        int offset=i%8+(i/8)*14;
        vec2 sum=vec2(0);
        for (int x=0;x<7;x++)
        {
            float z=tile[offset+x];
            sum+=vec2(z,z*z)*float(4-abs(x-3));
        }
        rows[i]=sum;
    }
    barrier();
    vec2 momentsXY=vec2(0);
    for (int y=0;y<7;y++) momentsXY+=rows[lane+y*8]*float(4-abs(y-3));
    imageStore(moments,p,vec4(momentsXY/256.0,0,1));
}
