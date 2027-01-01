#version 460

// Same eight words as Toy3D.Assets.Vertex. Using words avoids the std430 vec3 stride.
// Shared influences contain vertexCount+1 offsets followed by (bone, normalized weight) pairs.
layout(local_size_x = 64) in;
layout(set = 0, binding = 0, std430) readonly buffer Mesh { uint words[]; } source;
layout(set = 0, binding = 1, std430) readonly buffer Pose { mat4 transforms[]; } pose;
layout(set = 0, binding = 2, std430) writeonly buffer Output { uint words[]; } target;
layout(set = 0, binding = 3, std430) readonly buffer Influences { uint words[]; } rig;
layout(push_constant) uniform Sizes { uint vertices; uint bones; } sizes;

vec3 read3(uint address)
{
    return uintBitsToFloat(uvec3(source.words[address], source.words[address + 1], source.words[address + 2]));
}

void store3(uint address, vec3 value)
{
    uvec3 encoded = floatBitsToUint(value);
    target.words[address] = encoded.x;
    target.words[address + 1] = encoded.y;
    target.words[address + 2] = encoded.z;
}

void main()
{
    uint v = gl_GlobalInvocationID.x;
    if (v >= sizes.vertices) return;
    uint address = v * 8;
    uint weights = sizes.vertices + 1;
    uint end = rig.words[v + 1];
    vec3 p = read3(address);
    vec3 n = read3(address + 3);
    vec3 position = p, normal = n;
    for (uint i = rig.words[v]; i < end; ++i)
    {
        uint bone = rig.words[weights + 2 * i];
        float weight = uintBitsToFloat(rig.words[weights + 2 * i + 1]);
        position += weight * ((pose.transforms[bone] * vec4(p, 1.0)).xyz - p);
        normal += weight * (mat3(pose.transforms[bone + sizes.bones]) * n - n);
    }
    if (dot(normal, normal) > 1e-12) normal = normalize(normal);
    store3(address, position);
    store3(address + 3, normal);
    target.words[address + 6] = source.words[address + 6];
    target.words[address + 7] = source.words[address + 7];
}
