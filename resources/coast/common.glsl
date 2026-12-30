struct LocalLamp { vec4 positionRange; vec4 radianceOuter; vec4 directionInner; vec4 shadow; };
layout(std430, binding = 0) readonly buffer Parameters
{
    mat4 vp;
    mat4 inverseVP;
    mat4 previous;
    mat4 lightVP[3];
    vec4 eyeTime;
    vec4 sun;
    vec4 origin;
    vec4 size;
    vec4 jitter;
    vec4 sky;
    vec4 lighting;
    vec4 sea;
    vec4 lens;
    vec4 post;
    vec4 style;
    vec4 options;
    vec4 wind;
    vec4 fx;
    vec4 counts;
    uvec4 disabled;
    uvec4 diagnostic;
    vec4 streaming;
    vec4 lightParameters;
    vec4 atmosphere;
    vec4 precipitation;
    vec4 absorption;
    vec4 waveParameters;
    vec4 emitter;
    vec4 particles;
    vec4 simulation;
    vec4 film;
    vec4 grading;
    vec4 distortion;
    vec4 fieldParameters;
    vec4 raySettings;
    vec4 lightCount;
    LocalLamp lamps[64];
    uvec4 passes[64];
} scene;

#include "features.glsl"

layout(push_constant) uniform Dispatch { uvec4 value; } cmd;
struct Item { vec4 bounds; vec4 shape; vec4 color; };
struct Point { vec4 position; vec4 normal; vec4 color; };
layout(std430, binding = 1) readonly buffer Objects { Item values[]; } objects;
#ifdef COAST_BAKE
layout(std430, binding = 2) buffer Pages { vec4 texels[]; } pages;
#else
layout(std430, binding = 2) readonly buffer Pages { vec4 texels[]; } pages;
#endif
const uint TERRAIN_CAPACITY = 352u;
const uint DEBUG_MAP = 256u + 12u*65536u + TERRAIN_CAPACITY;
const uint PAGE_TEXELS = 33u*33u;
const uint ATLAS_TEXELS = PAGE_TEXELS*TERRAIN_CAPACITY;
const uint PAGE_TABLE = 2u*ATLAS_TEXELS;
const uint DIRTY_PAGES = PAGE_TABLE+7u*64u;
const uint TREE_BASE = DIRTY_PAGES+TERRAIN_CAPACITY;

uint pageSlot(uint virtualID)
{
    if (!enabled(F_VirtualTexture)) return min(virtualID,351u);
    return uint(clamp(pages.texels[PAGE_TABLE+min(virtualID,447u)].x,0.0,351.0));
}
#ifdef COAST_CULL
layout(std430, binding = 3) buffer Commands { uint values[]; } draws;
#else
layout(std430, binding = 3) readonly buffer Commands { uint values[]; } draws;
#endif
layout(std430, binding = 4) readonly buffer Beacon { Point vertices[]; } beacon;
// The baseline profile supports reads from these bindings in graphics stages.
#ifdef COAST_GRAPHICS
#define COAST_ACCESS readonly
#else
#define COAST_ACCESS
#endif
layout(std430, binding = 5) COAST_ACCESS buffer DepthChain { float z[]; } pyramid;
layout(std430, binding = 6) COAST_ACCESS buffer Waves { vec4 samples[]; } waves;
layout(std430, binding = 7) COAST_ACCESS buffer Simulation { vec4 values[]; } simulation;
layout(std430, binding = 8) readonly buffer Effects { vec4 values[]; } effects;
layout(std430, binding = 9) COAST_ACCESS buffer Metering
{
    float values[1024];
    vec4 lattice[];
} metering;
layout(binding = 10) uniform sampler2D colorMap;
layout(binding = 11) uniform sampler2D normalMap;
layout(binding = 12) uniform sampler2D depthMap;
layout(binding = 13) uniform sampler2D motionMap;
layout(binding = 14) uniform sampler2D shadows;
layout(binding = 15, rgba16f) COAST_ACCESS uniform image2D directColor;
layout(binding = 16, rgba16f) COAST_ACCESS uniform image2D surfaceColor;
layout(binding = 17, rgba16f) COAST_ACCESS uniform image2D historyA;
layout(binding = 18, rgba16f) COAST_ACCESS uniform image2D historyB;
layout(binding = 19, rg32f) COAST_ACCESS uniform image2D moments;
layout(binding = 20, rgba16f) COAST_ACCESS uniform image2D environmentMap;
layout(binding = 21, rgba16f) COAST_ACCESS uniform image2D waterColor;
layout(binding = 22, rgba16f) COAST_ACCESS uniform image2D fogColor;
#undef COAST_ACCESS

const float PI = 3.14159265;
const vec3 LUMA = vec3(0.2126, 0.7152, 0.0722);

float saturate(float x) { return clamp(x, 0.0, 1.0); }
float hash(vec2 p)
{
    vec3 t = fract(p.xyx * vec3(0.1031, 0.103, 0.0973));
    t += dot(t, t.yzx + 33.33);
    return fract((t.x + t.y) * t.z);
}

float noise2(vec2 p)
{
    if (!enabled(F_Noise)) return 0.5;
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(i), hash(i + vec2(1,0)), f.x),
               mix(hash(i + vec2(0,1)), hash(i + 1.0), f.x), f.y);
}

float fbm(vec2 p)
{
    float sum = 0.0;
    float a = 0.52;
    for (int i = 0; i < 5; i++)
    {
        sum += a * noise2(p);
        p = mat2(1.61, 1.25, -1.25, 1.61) * p + 2.41;
        a *= 0.49;
    }
    return sum;
}

vec2 noiseCoordinates(vec2 p)
{
    float seed=scene.simulation.x;
    return p*scene.fieldParameters.y+vec2(mod(seed,256.0),floor(seed/256.0))*0.03125;
}

float dissolveMask(vec3 world)
{
    return saturate(fbm(noiseCoordinates(world.xy*2.3+world.z)));
}
bool removed(float mask,float threshold) { return threshold>=1.0 || mask<threshold; }
vec3 dissolveView(float mask,float threshold)
{
    return enabled(F_Dissolve) ? vec3(1.0-smoothstep(0.0,0.08,mask-threshold),mask,0) : vec3(0);
}

vec3 worldAt(vec2 uv, float depth)
{
    vec4 p = scene.inverseVP * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return p.xyz / p.w;
}

// Projection M44 is one for an orthographic camera. Parallel rays start at different points on its plane.
bool orthographic() { return scene.grading.z==1.0; }
vec3 parallelRay() { return normalize(scene.inverseVP[2].xyz); }

vec3 rayAt(vec2 uv)
{
    if (orthographic()) return parallelRay();
    return normalize(worldAt(uv, 0.75) - worldAt(uv, 0.0));
}

vec3 rayOrigin(vec2 uv)
{
    if (!orthographic()) return scene.eyeTime.xyz;
    vec3 nearPoint=worldAt(uv,0.0);
    vec3 axis=parallelRay();
    return nearPoint-axis*dot(nearPoint-scene.eyeTime.xyz,axis);
}

vec3 viewRay(vec3 p)
{
    return orthographic() ? parallelRay() : normalize(p-scene.eyeTime.xyz);
}

float viewDistance(vec3 p)
{
    vec3 d=p-scene.eyeTime.xyz;
    return orthographic() ? dot(d,parallelRay()) : length(d);
}

vec2 project(vec3 p)
{
    vec4 q = scene.vp * vec4(p, 1);
    return q.xy / max(q.w, 0.0001) * 0.5 + 0.5;
}

vec2 velocity(vec3 position, vec2 uv)
{
    vec4 old = scene.previous * vec4(position, 1.0);
    return old.xy / max(old.w, 0.001) * 0.5 + 0.5 - uv + scene.jitter.xy / scene.size.xy;
}

float readZ(vec2 uv) { return textureLod(depthMap, uv, 0.0).r; }
vec4 envFetch(ivec2 p, int base, ivec2 size)
{
    return imageLoad(environmentMap,ivec2((p.x+size.x)%size.x,base+clamp(p.y,0,size.y-1)));
}

vec3 environmentAt(vec3 dir, int base, ivec2 size)
{
    float phi = abs(dir.x)+abs(dir.z)>1e-8 ? atan(dir.x,-dir.z) : 0.0;
    vec2 uv = vec2(phi/(2.0*PI)+0.5,acos(clamp(dir.y,-1.0,1.0))/PI);
    vec2 p = uv * vec2(size) - 0.5;
    ivec2 i = ivec2(floor(p));
    vec2 t = fract(p);
    return mix(mix(envFetch(i,base,size),envFetch(i+ivec2(1,0),base,size),t.x),
               mix(envFetch(i+ivec2(0,1),base,size),envFetch(i+1,base,size),t.x),t.y).rgb;
}

vec3 skyLookup(vec3 dir) { return environmentAt(dir,0,ivec2(256,128)); }

uint addressOf(uint mip, vec2 uv)
{
    uvec2 size = uvec2(scene.size.xy);
    uint start = 0u;
    for (uint i = 0u; i < mip && any(greaterThan(size, uvec2(1))); i++)
    {
        start += size.x * size.y;
        size = (size + 1u) / 2u;
    }
    // A mip texel covers 2^mip base pixels even when the last block is incomplete.
    uvec2 pixel = min(uvec2(clamp(uv, 0.0, 1.0) * scene.size.xy), uvec2(scene.size.xy) - 1u);
    uvec2 p = pixel >> min(mip, 31u);
    return start + p.x + p.y * size.x;
}

vec3 keyLight()
{
    float noon = smoothstep(0.0, 0.65, scene.sun.y);
    return mix(vec3(0.068, 0.108, 0.21), mix(vec3(6.4, 2.38, 0.78), vec3(8,7.4,6.5), noon),
        smoothstep(-0.095, 0.09, scene.sun.y)) * (1.0 - 0.62 * min(1.0, scene.sky.w));
}
