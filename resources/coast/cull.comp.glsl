#version 460
#extension GL_GOOGLE_include_directive : require
#define COAST_CULL
#include "common.glsl"
layout(local_size_x = 64) in;

void appendObject(uint group, uint id)
{
    uint slot = atomicAdd(draws.values[group * 8u + 1u], 1u);
    uint first = draws.values[group * 8u + 7u];
    draws.values[first + slot] = id;
    if (group == 4u) atomicAdd(draws.values[group * 8u + 4u], 1u);
}

void appendCaster(uint group, uint id, vec3 center, float radius)
{
    // The object limit is 65,536. The high half carries one rejection bit per cascade.
    // Keep CPU and GPU candidate lists identical. See CoastVisibility.RejectedCascades.
    uint rejected=enabled(F_CSM) ? 0u : 3u;
    for (uint level=rejected==0u ? 0u : 2u;level<3u;level++)
    {
        mat4 lightVP=scene.lightVP[level];
        vec2 clip=(lightVP*vec4(center,1)).xy;
        float extent=radius*length(vec3(lightVP[0].x,lightVP[1].x,lightVP[2].x));
        if (max(abs(clip.x),abs(clip.y))>1.0001+extent) rejected|=1u<<level;
    }
    if (rejected==7u) return;
    if (group!=6u)
    {
        appendObject(group,id|(rejected<<16u));
        return;
    }
    // Each resident tile produces one ground instance. Three compact lists fit in group 6.
    atomicAdd(draws.values[group*8u+1u],1u);
    for (uint level=0u;level<3u;level++)
    {
        if ((rejected&(1u<<level))!=0u) continue;
        uint slot=atomicAdd(draws.values[128u+level*4u+1u],1u);
        draws.values[draws.values[group*8u+7u]+level*TERRAIN_CAPACITY+slot]=id;
    }
}

bool hidden(vec3 center, float radius, mat4 rows)
{
    // Bound x/w, y/w and z/w for every point of the sphere, including off-axis projections.
    vec4 c = scene.vp * vec4(center, 1);
    float wMin = c.w - radius * length(rows[3].xyz);
    if (wMin <= 1e-5) return false;
    vec3 ndc = c.xyz / c.w;
    vec3 extent;
    for (int i = 0; i < 3; i++)
        extent[i] = radius * length(rows[i].xyz - ndc[i] * rows[3].xyz) / wMin;
    float nearest = ndc.z - extent.z;
    if (nearest <= 0.0) return false;
    vec2 lo = clamp((ndc.xy - extent.xy) * 0.5 + 0.5, 0.0, 1.0);
    vec2 hi = clamp((ndc.xy + extent.xy) * 0.5 + 0.5, 0.0, 1.0);
    uvec2 largest = uvec2(scene.size.xy) - 1u;
    uvec2 a = min(uvec2(lo * scene.size.xy), largest);
    uvec2 b = min(uvec2(hi * scene.size.xy), largest);
    if (!enabled(F_HiZ))
    {
        // Exhaustive full-resolution test for small objects. Keep large rectangles conservatively.
        if (any(greaterThan(b - a, uvec2(7)))) return false;
        for (uint y = a.y; y <= b.y; y++)
        for (uint x = a.x; x <= b.x; x++)
            if (texelFetch(depthMap, ivec2(x,y), 0).r + 0.000001 >= nearest) return false;
        return true;
    }
    uint mip = uint(findMSB(max(b.x-a.x, b.y-a.y)) + 1);
    // The inclusive pixel rectangle spans at most two blocks on each axis.
    float z = max(max(pyramid.z[addressOf(mip, lo)], pyramid.z[addressOf(mip, hi)]),
                  max(pyramid.z[addressOf(mip, vec2(lo.x, hi.y))], pyramid.z[addressOf(mip, vec2(hi.x, lo.y))]));
    return z + 0.000001 < nearest;
}

void mark(vec3 center, uint reason)
{
    if (!inspecting(F_FrustumCulling) && !inspecting(F_OcclusionCulling)) return;
    ivec2 cell = ivec2(floor(center.xz - scene.eyeTime.xz + 128.0));
    if (all(greaterThanEqual(cell,ivec2(0))) && all(lessThan(cell,ivec2(256))))
        atomicMax(draws.values[DEBUG_MAP + uint(cell.x + cell.y * 256)],reason);
}

vec3 streamVector(uint start)
{
    return uintBitsToFloat(uvec3(draws.values[start],draws.values[start+1u],draws.values[start+2u]));
}

// Each mesh/material batch owns its own compact output range. No readback or drawIndirectFirstInstance required.
bool cullMesh(uint id)
{
    uint phase=cmd.value.x, start=cmd.value.z;
    uint b=start+id*8u;
    vec3 center=streamVector(b), extent=streamVector(b+4u);
    float radius=length(extent);
    bool large=radius>=0.15*length(center-scene.eyeTime.xyz);
    if ((phase==1u && !large) || (phase==2u && large)) return false;
    // Camera-invisible casters are still needed in the shadow draws and acceleration structure.
    if ((draws.values[b+3u]&0x80000000u)!=0u)
    {
        atomicAdd(draws.values[107],1u);
        return false;
    }
    mat4 planes=transpose(scene.vp);
    if (enabled(F_FrustumCulling))
    for (int i=0;i<6;i++)
    {
        vec4 plane=i==4 ? planes[2] : planes[3]+(i%2==0 ? 1.0 : -1.0)*planes[i/2];
        if (dot(plane,vec4(center,1))+dot(abs(plane.xyz),extent)<-0.00001)
        {
            mark(center,2u);
            atomicAdd(draws.values[107],1u);
            return false;
        }
    }
    if (phase==2u && hidden(center,radius,planes))
    {
        mark(center,3u);
        atomicAdd(draws.values[105],1u);
        atomicAdd(draws.values[107],1u);
        return false;
    }
    mark(center,1u);
    uint command=draws.values[b+3u]+(phase==2u ? 5u : 0u);
    atomicAdd(draws.values[command+1u],1u);
    atomicAdd(draws.values[106],1u);
    atomicAdd(draws.values[108],draws.values[command]/3u);
    atomicAdd(draws.values[126],1u);
    return true;
}

// Atomic reservation gives a different draw order when workgroups finish in a
// different order. Store one visibility bit per instance and rank it within its
// original batch so that equal-depth fragments have deterministic winners.
shared uint localMask[2];
shared uint chunkTotals[64];

uint maskStart()
{
    return cmd.value.z+cmd.value.y*(8u+2u*cmd.value.w);
}

uint maskWords() { return (cmd.value.y+31u)/32u; }

// One group scans contiguous chunks of mask words. No subgroup-size dependency.
void scanMasks()
{
    uint lane=gl_LocalInvocationID.x, words=maskWords(), start=maskStart();
    uint chunk=(words+63u)/64u;
    uint first=lane*chunk, end=min(first+chunk,words);
    uint total=0u;
    for (uint i=first;i<end;i++) total+=bitCount(draws.values[start+i]);
    chunkTotals[lane]=total;
    barrier();
    uint prefix=0u;
    for (uint i=0u;i<lane;i++) prefix+=chunkTotals[i];
    for (uint i=first;i<end;i++)
    {
        draws.values[start+words+i]=prefix;
        prefix+=bitCount(draws.values[start+i]);
    }
}

uint visibleBefore(uint id)
{
    uint word=id/32u, lower=(1u<<(id%32u))-1u;
    if (cmd.value.y<=64u)
        return (word==0u ? 0u : uint(bitCount(localMask[0])))+bitCount(localMask[word]&lower);
    uint start=maskStart();
    return draws.values[start+maskWords()+word]+bitCount(draws.values[start+word]&lower);
}

void scatterMesh(uint id)
{
    uint count=cmd.value.y, start=cmd.value.z, stride=cmd.value.w;
    uint first=draws.values[start+id*8u+7u];
    uint index=first+visibleBefore(id)-visibleBefore(first);
    uint source=start+8u*count+stride*id;
    uint target=start+8u*count+stride*(count+index);
    for (uint i=0u;i<stride;i++) draws.values[target+i]=draws.values[source+i];
}

void meshGroup(uint group)
{
    uint lane=gl_LocalInvocationID.x, id=group*64u+lane;
    if (lane<2u) localMask[lane]=0u;
    barrier();
    bool visible=id<cmd.value.y && cullMesh(id);
    if (visible) atomicOr(localMask[lane/32u],1u<<(lane%32u));
    barrier();
    if (cmd.value.y<=64u)
    {
        if (visible) scatterMesh(id);
    }
    else if (lane<2u && group*2u+lane<maskWords())
        draws.values[maskStart()+group*2u+lane]=localMask[lane];
}

// Restore source order for adjacent patches at identical rasterized depth.
// Each group has at most 352 pages. The packed ordinal is local to primary draws.
shared uint patches[TERRAIN_CAPACITY];
const uint PATCH_WORDS=(TERRAIN_CAPACITY+31u)/32u;
shared uint patchMask[PATCH_WORDS];

void orderGround(uint group)
{
    uint lane=gl_LocalInvocationID.x;
    uint count=draws.values[group*8u+1u];
    uint first=draws.values[group*8u+7u];
    if (lane<PATCH_WORDS) patchMask[lane]=0u;
    barrier();
    for (uint i=lane; i<count; i+=64u)
    {
        uint entry=draws.values[first+i], page=entry>>16u;
        patches[page]=entry&65535u;
        atomicOr(patchMask[page/32u],1u<<(page%32u));
    }
    barrier();
    uint prefix=0u, bit=1u<<(lane%32u);
    for (uint word=0u; word<PATCH_WORDS; word+=2u)
    {
        uint lo=patchMask[word], hi=word+1u<PATCH_WORDS ? patchMask[word+1u] : 0u;
        uint mask=lane<32u ? lo : hi;
        if ((mask&bit)!=0u)
        {
            uint rank=prefix+uint(bitCount(mask&(bit-1u)))+(lane<32u ? 0u : uint(bitCount(lo)));
            draws.values[first+rank]=patches[word*32u+lane];
        }
        prefix+=uint(bitCount(lo)+bitCount(hi));
    }
}

void main()
{
    uint id = gl_GlobalInvocationID.x;
    if (cmd.value.x==3u)
    {
        uint scan=cmd.value.y>64u ? 1u : 0u;
        if (gl_WorkGroupID.x<scan) scanMasks();
        else orderGround(gl_WorkGroupID.x==scan ? 0u : 12u);
        return;
    }
    if (cmd.value.x==4u)
    {
        if (id<cmd.value.y && (draws.values[maskStart()+id/32u]&(1u<<(id%32u)))!=0u)
            scatterMesh(id);
        return;
    }
    uint objectGroups=(uint(scene.counts.x)+63u)/64u;
    if (gl_WorkGroupID.x>=objectGroups)
    {
        meshGroup(gl_WorkGroupID.x-objectGroups);
        return;
    }
    if (id>=uint(scene.counts.x)) return;
    Item obj = objects.values[id];
    vec3 center = obj.bounds.xyz;
    // The sign of the radius masks only primary visibility. Hidden props can still cast shadows.
    float r = abs(obj.bounds.w);
    uint kind = uint(obj.shape.w);
    bool cards = enabled(F_Impostor);
    if (kind == 3u) kind = 2u;
    float dist = length(center - scene.eyeTime.xyz);
    uint phase = cmd.value.x;
    uint caster=kind==2u && cards && dist>=59.0 ? 3u : kind;
    if (phase != 2u && dist < 510.0 + r && (kind != 4u || dist < 22.0)) appendCaster(caster + 6u, id, center, r);
    if (obj.bounds.w < 0.0) return;
    bool occluder = kind == 0u || kind == 5u;
    if ((phase == 1u && !occluder) || (phase == 2u && occluder)) return;
    if (kind == 4u && dist > 43.0) return;
    float height=abs(center.y-scene.eyeTime.y);
    bool card=kind==2u && cards && dist>47.0 && height<0.87*dist;
    bool transition=card && (dist<59.0 || height>0.75*dist);
    if (card && !transition) kind=3u;
    mat4 planes = transpose(scene.vp);
    if (enabled(F_FrustumCulling))
    for (int i = 0; i < 6; i++)
    {
        vec4 plane = i == 4 ? planes[2] : planes[3] + (i % 2 == 0 ? 1.0 : -1.0) * planes[i / 2];
        if (dot(plane, vec4(center, 1)) < -r * length(plane.xyz)) { mark(center, 2u); return; }
    }
    if (phase == 2u && hidden(center, r, planes))
    {
        mark(center, 3u);
        atomicAdd(draws.values[105],1u);
        return;
    }
    if (kind==0u)
    {
        uint page = uint(obj.shape.z);
        atomicOr(draws.values[112u + page/32u],1u << (page%32u));
        id|=uint(obj.color.a)<<16u;
    }
    if (transition)
    {
        appendObject(3u,id);
        atomicAdd(draws.values[109],1u);
    }
    mark(center, 1u);
    appendObject(kind==0u && obj.shape.y>=2.0 ? 12u : kind, id);
}
