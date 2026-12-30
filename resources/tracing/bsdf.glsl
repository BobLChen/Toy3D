// The surface model numbers follow Toy3D.Scenes.SurfaceModel.
const int diffuse = 0;
const int coated = 1;
const int metal = 2;
const int mirror = 3;
const int thinGlass = 4;
const int glass = 5;
const int isotropic = 6;

float dielectric(float cosine, float eta)
{
    float c = clamp(cosine, 0.0, 1.0);
    float t2 = 1.0 - eta * eta * (1.0 - c * c);
    if (t2 <= 0.0) return 1.0;
    float t = sqrt(t2);
    float rs = (eta * c - t) / (eta * c + t);
    float rp = (c - eta * t) / (c + eta * t);
    return (rs * rs + rp * rp) * 0.5;
}

float smith(float cosine, float alpha)
{
    float c2 = cosine * cosine;
    return 2.0 * cosine / max(cosine + sqrt(c2 + alpha * alpha * (1.0 - c2)), 1e-7);
}

// GGX visible normals, sampled in the stretched view's hemisphere.
vec3 visibleNormal(vec3 v, float alpha)
{
    vec3 stretched = normalize(vec3(alpha * v.xy, v.z));
    vec3 t = stretched.z < 0.99999 ? normalize(vec3(-stretched.y, stretched.x, 0)) : vec3(1, 0, 0);
    vec2 d = disk();
    d.y = mix(sqrt(max(0.0, 1.0 - d.x * d.x)), d.y, 0.5 + 0.5 * stretched.z);
    vec3 h = t * d.x + cross(stretched, t) * d.y + stretched * sqrt(max(0.0, 1.0 - dot(d, d)));
    return normalize(vec3(alpha * h.xy, max(h.z, 0.0)));
}

float specularProbability(Surface s, float nv)
{
    if (s.type != coated) return s.type == diffuse ? 0.0 : 1.0;
    float f = dielectric(nv, 1.0 / s.ior);
    float base = dot(s.color, vec3(0.33333));
    return clamp(f / max(f + (1.0 - f) * base, 1e-6), 0.08, 0.96);
}

// Return BSDF times incident cosine and the matching mixture density in solid angle.
vec3 evaluate(Surface s, vec3 v, vec3 l, out float pdf)
{
    if (s.type == isotropic)
    {
        pdf = 0.25 / pi;
        return s.color * pdf;
    }
    pdf = 0.0;
    float nl = dot(s.normal, l), nv = dot(s.normal, v);
    if (nl <= 0.0 || nv <= 0.0 || dot(s.geometric, l) <= 0.0) return vec3(0);
    float p = specularProbability(s, nv);
    vec3 value = vec3(0);
    if (s.type == diffuse || s.type == coated)
    {
        value = s.color * (nl / pi);
        pdf = (1.0 - p) * nl / pi;
        if (s.type == diffuse) return value;
        float eta = 1.0 / s.ior;
        float fi = dielectric(nv, eta), fo = dielectric(nl, eta);
        float internalF = clamp(-1.44 * eta * eta + 0.71 * eta + 0.668 + 0.0636 / eta, 0.0, 0.99);
        value *= (1.0 - fi) * (1.0 - fo) * eta * eta / max(1.0 - s.color * internalF, vec3(0.01));
    }
    if (s.roughness > 0.0 && (s.type == metal || s.type == coated))
    {
        vec3 h = normalize(v + l);
        float nh = clamp(dot(s.normal, h), 0.0, 1.0);
        float vh = clamp(dot(v, h), 0.0, 1.0);
        float a = max(s.roughness, 0.002);
        float f = nh * nh * (a * a - 1.0) + 1.0;
        float distribution = a * a / (pi * f * f);
        float density = distribution * smith(nv, a) / (4.0 * nv);
        vec3 fresnel = s.type == coated ? vec3(dielectric(vh, 1.0 / s.ior))
            : mix(s.color, vec3(1), pow(1.0 - vh, 5.0));
        value += fresnel * density * smith(nl, a);
        pdf += p * density;
    }
    return value;
}

vec3 scatter(Surface s, vec3 v, out vec3 l, out float pdf)
{
    if (s.type == isotropic)
    {
        vec2 r = randomPair();
        float z = 1.0 - 2.0 * r.x;
        l = vec3(sqrt(max(0.0, 1.0 - z * z)) * vec2(cos(2.0 * pi * r.y), sin(2.0 * pi * r.y)), z);
        pdf = 0.25 / pi;
        return s.color;
    }
    pdf = 0.0;
    float nv = clamp(dot(s.normal, v), 0.0, 1.0);
    l = reflect(-v, s.normal);
    if (s.type == mirror) return s.color;
    if (s.type == thinGlass || s.type == glass)
    {
        float eta = s.entering || s.type == thinGlass ? 1.0 / s.ior : s.ior;
        float f = dielectric(nv, eta);
        if (s.type == thinGlass) f = 2.0 * f / (1.0 + f);
        if (randomFloat() >= f)
        {
            l = s.type == thinGlass ? -v : refract(-v, s.normal, eta);
            return s.color * (s.type == thinGlass ? 1.0 : eta * eta);
        }
        return vec3(1);
    }
    float p = specularProbability(s, nv);
    mat3 frame = basis(s.normal);
    if (randomFloat() < p)
    {
        if (s.roughness <= 0.0)
        {
            if (s.type == coated) return vec3(dielectric(nv, 1.0 / s.ior) / p);
            return mix(s.color, vec3(1), pow(1.0 - nv, 5.0));
        }
        l = reflect(-v, frame * visibleNormal(transpose(frame) * v, max(s.roughness, 0.002)));
    }
    else
    {
        vec2 d = disk();
        l = frame * vec3(d, sqrt(max(0.0, 1.0 - dot(d, d))));
    }
    vec3 value = evaluate(s, v, l, pdf);
    return pdf > 0.0 ? value / pdf : vec3(0);
}
