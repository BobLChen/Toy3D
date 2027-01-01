#version 460

// ParticleStream packs eight header vectors, two vectors per instruction and eight per step.
layout(local_size_x = 64) in;
layout(push_constant) uniform Command { uint phase, totals; } cmd;
shared uint live[2];
shared uint prefix;
struct Particle
{
    vec4 posAge;
    vec4 velLife;
    vec4 prevAngle;
    vec4 seed;
    vec4 tint;
    vec4 extra;
};

layout(set = 0, binding = 0, std430) readonly buffer Input { uvec4 raw[]; };
layout(set = 0, binding = 1, std430) buffer Pool { Particle particles[]; };
layout(set = 0, binding = 2, std430) buffer Output { uint words[]; };

vec4 data(uint address) { return uintBitsToFloat(raw[address]); }

float uniform01(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint v = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return float(((v >> 22u) ^ v) >> 8) * (1.0 / 16777216.0);
}

vec4 unitVector(vec3 v)
{
    return dot(v, v) <= 1e-12 ? vec4(0) : vec4(normalize(v), 0);
}

// Same topologically sorted opcodes as ParticleKernel.Evaluate. Slot zero is an unconnected port.
struct Result
{
    vec3 offset, impulse, force;
    float drag, spin, size;
    vec4 tint;
};

Result evaluate(bool spawn, Particle p, vec3 origin)
{
    Result result = Result(vec3(0), vec3(0), vec3(0), 0, 0, 1, vec4(1));
    vec4 r[65];
    r[0] = vec4(0);
    uint at = 8 + (spawn ? 0 : 2 * raw[1].x);
    uint end = at + 2 * (spawn ? raw[1].x : raw[1].y);
    for (; at < end; at += 2)
    {
        uvec3 op = raw[at].xyz;
        vec4 a = r[op.z & 255u];
        vec4 b = r[(op.z >> 8) & 255u];
        vec4 v;
        switch (op.x)
        {
            case 0: v = data(at + 1); break;
            case 1: v = vec4(p.seed.xyz, 0); break;
            case 2: v = unitVector(vec3(p.seed.x, 0, p.seed.z)); break;
            case 3: v = vec4(p.seed.w); break;
            case 4: v = vec4(p.posAge.w / p.velLife.w); break;
            case 5: v = vec4(p.posAge.w); break;
            case 6: v = vec4(p.posAge.xyz - origin, 0); break;
            case 7: v = vec4(p.velLife.xyz, 0); break;
            case 8: v = vec4(length(p.velLife.xyz)); break;
            case 9: v = a + b; break;
            case 10: v = a * b; break;
            case 11: v = mix(a, b, clamp(r[op.z >> 16].x, 0, 1)); break;
            case 12: v = 1 - a; break;
            case 13: v = sin(a); break;
            case 14: v = smoothstep(0.0, 1.0, a); break;
            case 15: v = unitVector(a.xyz); break;
            case 16: v = vec4(-a.z, 0, a.x, 0); break;
            case 17: result.offset = a.xyz; continue;
            case 18: result.impulse = a.xyz; continue;
            case 19: result.force = a.xyz; continue;
            case 20: result.drag = clamp(a.x, 0, 100); continue;
            case 21: result.spin = a.x; continue;
            case 22: result.tint = clamp(a, 0, 100); continue;
            case 23: result.size = clamp(a.x, 0, 100); continue;
            default: continue;
        }
        r[op.y] = clamp(v, -10000, 10000);
    }
    return result;
}

void simulate(inout Particle p, uint index, uint at)
{
    uvec4 births = raw[at];
    vec4 acceleration = data(at + 6);
    float dt = acceleration.w;
    vec3 origin = data(at + 4).xyz;
    if (dt > 0 && p.velLife.w > 0)
    {
        p.posAge.w += dt;
        if (p.posAge.w >= p.velLife.w) p.velLife.w = 0;
        else
        {
            Result update = evaluate(false, p, origin);
            vec3 force = acceleration.xyz + update.force;
            p.tint = update.tint;
            p.extra.x = update.size;
            p.prevAngle = vec4(p.posAge.xyz, p.prevAngle.w + (p.seed.y * 6 + update.spin) * dt);
            p.velLife.xyz *= exp(-update.drag * dt);
            p.posAge.xyz += (p.velLife.xyz + force * (dt * 0.5)) * dt;
            p.velLife.xyz += force * dt;
        }
    }
    uint relative = (index + raw[0].x - births.x) % raw[0].x;
    if (relative >= births.y) return;

    uint random = (births.z + relative) ^ (births.w * 2654435769u);
    float y = 2 * uniform01(random) - 1;
    float angle = 6.28318530718 * uniform01(random);
    float radius = sqrt(max(0, 1 - y*y));
    float lifetime = data(at + 7).x * (0.8 + 0.2 * uniform01(random));
    p.seed = vec4(radius * cos(angle), y, radius * sin(angle), uniform01(random));
    mat3 basis = mat3(data(at + 1).xyz, data(at + 2).xyz, data(at + 3).xyz);
    vec4 launch = data(at + 5);
    p.posAge = vec4(origin, 0);
    p.velLife = vec4(basis * launch.xyz + p.seed.xyz * (launch.w * p.seed.w), lifetime);
    Result initial = evaluate(true, p, origin);
    p.posAge.xyz += basis * initial.offset;
    p.velLife.xyz += basis * initial.impulse;
    p.prevAngle = vec4(p.posAge.xyz, angle);
    Result update = evaluate(false, p, origin);
    p.tint = update.tint;
    p.extra = vec4(update.size, 0, 0, 0);
}

void store4(uint at, vec4 value)
{
    uvec4 bits = floatBitsToUint(value);
    words[at] = bits.x;
    words[at + 1] = bits.y;
    words[at + 2] = bits.z;
    words[at + 3] = bits.w;
}

void storeModel(uint at, float size, float c, float s, vec3 position)
{
    store4(at, vec4(c, 0, -s, 0));
    store4(at + 4, vec4(0, size, 0, 0));
    store4(at + 8, vec4(s, 0, c, 0));
    store4(at + 12, vec4(position, 1));
}

// The instance range is followed by two visibility words per workgroup.
// Each scatter counts preceding bits, independent of workgroup scheduling.
void main()
{
    uint i = gl_GlobalInvocationID.x, lane = gl_LocalInvocationID.x;
    uint group = gl_WorkGroupID.x, groups = gl_NumWorkGroups.x;
    uint masks = 8u + 44u * raw[0].y;
    uint bit = 1u << (lane & 31u);
    Particle p;
    if (cmd.phase == 0)
    {
        if (lane < 2) live[lane] = 0;
        if (lane == 0) prefix = group * 64;
        barrier();
        if (i < raw[0].y)
        {
            if (i < raw[0].z) p = particles[i];
            else p = Particle(vec4(0), vec4(0), vec4(0), vec4(0), vec4(0), vec4(0));
            uint at = 8 + 2 * (raw[1].x + raw[1].y);
            for (uint step = 0; step < raw[0].w; ++step, at += 8) simulate(p, i, at);
            if (raw[0].w != 0) particles[i] = p;
            if (p.velLife.w > 0 && mix(data(4).x, data(4).y, p.posAge.w / p.velLife.w) * p.extra.x >= 1e-5)
                atomicOr(live[lane / 32], bit);
        }
        barrier();
        uint count = bitCount(live[0]) + bitCount(live[1]);
        if (i == 0)
        {
            words[0] = raw[1].w;
            words[1] = groups == 1 ? count : raw[0].y;
            words[2] = raw[1].z;
            words[3] = 0;
            words[4] = 0;
            if (groups == 1) words[5] = 0;
            words[6] = 1;
            words[7] = 1;
        }
        if (groups > 1)
        {
            if (lane < 2) words[masks + group * 2 + lane] = live[lane];
            if (lane == 0 && group / 32 < (groups - 1) / 32)
                atomicAdd(words[cmd.totals + group / 32], count);
            // Dense groups can write directly. Only holes require a scatter.
            if (count < min(64u, raw[0].y - group * 64))
            {
                if (lane == 0) atomicExchange(words[5], groups);
                return;
            }
        }
    }
    else
    {
        if (lane < 2) live[lane] = words[masks + group * 2 + lane];
        if (lane == 0) prefix = 0;
        // Count whole 2048-slot blocks and only the preceding masks in this block.
        uint block = group / 32;
        uint count = lane < block ? words[cmd.totals + lane] : 0;
        uint j = block * 64 + lane;
        if (j < group * 2) count += bitCount(words[masks + j]);
        barrier();
        if (count > 0) atomicAdd(prefix, count);
        barrier();
        uint visible = bitCount(live[0]) + bitCount(live[1]);
        if (group == groups - 1 && lane == 0) words[1] = prefix + visible;
        if (prefix == group * 64 && visible == min(64u, raw[0].y - prefix)) return;
    }
    uint mask = live[lane / 32];
    if ((mask & bit) == 0) return;
    if (cmd.phase != 0) p = particles[i];
    uint index = prefix + bitCount(mask & (bit - 1));
    if (lane >= 32) index += bitCount(live[0]);
    float phase = p.posAge.w / p.velLife.w;
    float size = mix(data(4).x, data(4).y, phase) * p.extra.x;

    // InstanceData uses packed System.Numerics fields, including a three-word emission at offset 24.
    uint base = 8 + 44 * index;
    float c = cos(p.prevAngle.w) * size, s = sin(p.prevAngle.w) * size;
    storeModel(base, size, c, s, p.posAge.xyz);
    store4(base + 16, mix(data(2), data(3), phase) * p.tint * data(5));
    store4(base + 20, data(6));
    words[base + 24] = raw[7].x;
    words[base + 25] = raw[7].y;
    words[base + 26] = raw[7].z;
    storeModel(base + 27, size, c, s, p.prevAngle.xyz);
    words[base + 43] = raw[7].w;
}
