const float pi = 3.14159265;
const float epsilon = 0.00003;
uint state;

float randomFloat()
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return float(((word >> 22u) ^ word) >> 8u) * (1.0 / 16777216.0);
}

vec2 randomPair()
{
    float x = randomFloat();
    return vec2(x, randomFloat());
}

mat3 basis(vec3 n)
{
    vec3 axis = abs(n.z) < 0.999 ? vec3(0, 0, 1) : vec3(1, 0, 0);
    vec3 t = normalize(cross(axis, n));
    return mat3(t, cross(n, t), n);
}

vec2 disk()
{
    vec2 r = randomPair();
    return sqrt(r.x) * vec2(cos(2.0 * pi * r.y), sin(2.0 * pi * r.y));
}

struct Hit
{
    uint triangle;
    vec3 bary;
    float distance;
};

struct Surface
{
    vec3 position;
    vec3 geometric;
    vec3 normal;
    vec3 color;
    vec3 emission;
    float ior;
    float roughness;
    float lightPower;
    int type;
    bool entering;
};

uint surfaceId(uint face)
{
    return indices.values[4u + 3u * indices.values[0] + face];
}

Point corner(uint face, uint index)
{
    return vertices.points[indices.values[4u + 3u * face + index]];
}

vec2 texcoord(Point p)
{
    return vec2(p.p.w, p.n.w);
}

vec3 texel(int index, vec2 uv, float lod)
{
    return textureLod(maps[nonuniformEXT(index)], uv, lod).rgb;
}

bool intersect(vec3 origin, vec3 direction, float farPlane, bool shadow, out Hit hit)
{
    if (any(isnan(direction)) || any(isinf(direction)) || any(isnan(origin)) || any(isinf(origin)) ||
        dot(direction, direction) < 1e-12 || !(farPlane > epsilon)) return false;
    float nearPlane = epsilon;
    for (int layer = 0; layer < 16 && nearPlane < farPlane; layer++)
    {
        rayQueryEXT query;
        rayQueryInitializeEXT(query, scene, gl_RayFlagsOpaqueEXT, 255, origin, nearPlane, direction, farPlane);
        while (rayQueryProceedEXT(query)) {}
        if (rayQueryGetIntersectionTypeEXT(query, true) == gl_RayQueryCommittedIntersectionNoneEXT) return false;
        hit.triangle = uint(rayQueryGetIntersectionPrimitiveIndexEXT(query, true));
        vec2 b = rayQueryGetIntersectionBarycentricsEXT(query, true);
        hit.bary = vec3(1.0 - b.x - b.y, b);
        hit.distance = rayQueryGetIntersectionTEXT(query, true);
        Material m = surfaces.items[surfaceId(hit.triangle)];
        float opacity = m.color.a;
        if (m.maps.y >= 0.0)
        {
            vec2 uv = texcoord(corner(hit.triangle, 0u)) * hit.bary.x +
                      texcoord(corner(hit.triangle, 1u)) * b.x + texcoord(corner(hit.triangle, 2u)) * b.y;
            opacity *= texel(int(m.maps.y), uv, 0.0).r;
        }
        if (shadow && int(m.emission.a) == 4) opacity *= 0.08;
        if (opacity >= 1.0 || randomFloat() < opacity) return true;
        nearPlane = hit.distance + epsilon;
    }
    return false;
}

Surface shading(Hit hit, vec3 position, vec3 direction, float footprint)
{
    uint face = hit.triangle;
    Point a = corner(face, 0u), b = corner(face, 1u), c = corner(face, 2u);
    Material m = surfaces.items[surfaceId(face)];
    vec3 e1 = b.p.xyz - a.p.xyz;
    vec3 e2 = c.p.xyz - a.p.xyz;
    vec3 g = cross(e1, e2);
    bool entering = dot(g, direction) < 0.0;
    vec3 geometric = normalize(entering ? g : -g);
    vec3 n = normalize(a.n.xyz * hit.bary.x + b.n.xyz * hit.bary.y + c.n.xyz * hit.bary.z);
    if (dot(n, geometric) < 0.0) n = -n;
    vec2 d1 = texcoord(b) - texcoord(a), d2 = texcoord(c) - texcoord(a);
    vec2 uv = texcoord(a) + d1 * hit.bary.y + d2 * hit.bary.z;
    float det = d1.x * d2.y - d1.y * d2.x;
    int colorMap = int(m.parameters.w);
    vec2 resolution = vec2(textureSize(maps[nonuniformEXT(colorMap)], 0));
    float area = max(length(g), 1e-12);
    float density = sqrt(abs(det) * resolution.x * resolution.y / area);
    float lod = max(0.0, log2(max(footprint * density, 0.0001)) - 3.0);
    vec3 color = m.color.rgb * texel(colorMap, uv, lod);

    if (m.maps.x >= 0.0 && abs(det) > 1e-10)
    {
        int heightMap = int(m.maps.x);
        vec2 stepUV = 1.0 / vec2(textureSize(maps[nonuniformEXT(heightMap)], 0));
        float h = texel(heightMap, uv, lod).r;
        vec2 delta = vec2(texel(heightMap, uv + vec2(stepUV.x, 0), lod).r - h,
                          texel(heightMap, uv + vec2(0, stepUV.y), lod).r - h) / stepUV;
        vec3 dpdu = (e1 * d2.y - e2 * d1.y) / det;
        vec3 dpdv = (e2 * d1.x - e1 * d2.x) / det;
        vec3 gradient = delta.x * dpdu / max(dot(dpdu, dpdu), 1e-10) +
                        delta.y * dpdv / max(dot(dpdv, dpdv), 1e-10);
        n = normalize(n - gradient * m.parameters.z);
    }
    if (m.maps.w >= 0.0 && abs(det) > 1e-10)
    {
        vec3 tangent = (e1 * d2.y - e2 * d1.y) / det;
        tangent = normalize(tangent - n * dot(n, tangent));
        vec3 bitangent = cross(n, tangent) * (entering ? sign(det) : -sign(det));
        // The upper half of the normal-map selector denotes two-channel BC5 input.
        int normalIndex = int(m.maps.w);
        vec3 mapped = texel(normalIndex & 15, uv, lod) * 2.0 - 1.0;
        if (normalIndex >= 16) mapped.z = sqrt(max(0.0, 1.0 - dot(mapped.xy, mapped.xy)));
        n = normalize(mat3(tangent, bitangent, n) * mapped);
    }
    if (dot(n, direction) >= 0.0) n = geometric;
    return Surface(position, geometric, n, color, m.emission.rgb, m.parameters.y,
        m.parameters.x, m.maps.z, int(m.emission.a), entering);
}
