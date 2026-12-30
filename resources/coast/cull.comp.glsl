#version 460
#extension GL_GOOGLE_include_directive : require
#define COAST_CULL
#include "common.glsl"
layout(local_size_x = 64) in;

void appendObject(uint group, uint id)
{
    uint slot = atomicAdd(draws.values[group * 8u + 1u], 1u);
    draws.values[256u + group * 65536u + slot] = id;
    if (group == 4u) atomicAdd(draws.values[group * 8u + 4u], 1u);
}

bool hidden(vec3 center, float radius)
{
    vec4 c = scene.previous * vec4(center, 1);
    if (c.w <= radius * 2.0) return false;
    vec2 uv = c.xy / c.w * 0.5 + 0.5;
    // A conservative projected footprint. The farthest of the covered depth blocks must occlude the sphere.
    vec2 halfWidth = vec2(2.3 * radius / (c.w - radius)) + 2.0 / scene.size.xy;
    if (any(lessThan(uv - halfWidth, vec2(0))) || any(greaterThan(uv + halfWidth, vec2(1)))) return false;
    uint mip = uint(max(ceil(log2(2.0 * max(halfWidth.x * scene.size.x, halfWidth.y * scene.size.y))), 0.0));
    float z = 0.0;
    for (int y = -1; y <= 1; y++)
    for (int x = -1; x <= 1; x++) z = max(z, pyramid.z[addressOf(mip, uv + vec2(x,y) * halfWidth)]);
    vec3 nearest = center + normalize(scene.eyeTime.xyz - center) * (radius * 1.4);
    vec4 q = scene.previous * vec4(nearest, 1);
    return z + 0.000015 < q.z / q.w;
}

void main()
{
    uint id = gl_GlobalInvocationID.x;
    if (id >= uint(scene.counts.x)) return;
    Item obj = objects.values[id];
    vec3 center = obj.bounds.xyz;
    float r = obj.bounds.w;
    uint kind = uint(obj.shape.w);
    float dist = length(center - scene.eyeTime.xyz);
    if (dist < 510.0 + r && (kind != 4u || dist < 22.0)) appendObject(kind + 6u, id);
    if (kind == 4u && dist > 43.0) return;
    if (kind == 2u && dist > 53.0) kind = 3u;
    mat4 planes = transpose(scene.vp);
    for (int i = 0; i < 6; i++)
    {
        vec4 plane = i == 4 ? planes[2] : planes[3] + (i % 2 == 0 ? 1.0 : -1.0) * planes[i / 2];
        if (dot(plane, vec4(center, 1)) < -r * length(plane.xyz)) return;
    }
    if (kind != 0u && scene.counts.z > 0.0 && hidden(center, r))
    {
        atomicAdd(draws.values[97],1u);
        return;
    }
    appendObject(kind, id);
}
