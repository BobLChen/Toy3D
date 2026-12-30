#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "history.glsl"
layout(local_size_x=8,local_size_y=8) in;

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.zw)))) return;
    vec2 uv=(vec2(p)+0.5)/scene.size.zw;
    vec4 s=pixelAt(p,evenFrame());
    if (any(isnan(s.rgb)) || any(isinf(s.rgb))) s.rgb=vec3(0);
    s.rgb=clamp(s.rgb,0.0,enabled(F_HDR) ? 60000.0 : 1.0);
    s.a=imageLoad(surfaceColor,ivec2(uv*scene.size.xy)).a;
    if (evenFrame()) imageStore(historyA,p,s);
    else imageStore(historyB,p,s);
}
