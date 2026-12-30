float powerHeuristic(float a, float b)
{
    return (a * a) / max(a * a + b * b, 1e-20);
}

vec3 directLight(Surface s, vec3 v, vec3 origin)
{
    vec3 result = vec3(0);
    Hit blocker;
    float pdf;
    if (any(greaterThan(camera.sunFocus.rgb, vec3(0))))
    {
        vec3 sun = camera.directionAperture.xyz;
        if ((s.type == isotropic || dot(s.normal, sun) > 0.0) && !intersect(origin, sun, 1e5, true, blocker))
            result += camera.sunFocus.rgb * evaluate(s, v, sun, pdf);
    }
    uint count = indices.values[1];
    if (count == 0u) return result;

    // Importance sample an emissive triangle by luminance times area, then sample uniformly on it.
    uint start = 4u + 4u * indices.values[0];
    uint lo = 0u, hi = count - 1u;
    float choice = randomFloat();
    while (lo < hi)
    {
        uint mid = (lo + hi) / 2u;
        if (choice < uintBitsToFloat(indices.values[start + mid * 2u + 1u])) hi = mid;
        else lo = mid + 1u;
    }
    uint face = indices.values[start + lo * 2u];
    Material source = surfaces.items[surfaceId(face)];
    vec3 a = corner(face, 0u).p.xyz;
    vec3 u = corner(face, 1u).p.xyz - a, w = corner(face, 2u).p.xyz - a;
    vec2 r = randomPair();
    if (r.x + r.y > 1.0) r = 1.0 - r;
    vec3 direction = a + u * r.x + w * r.y - origin;
    float d = length(direction);
    if (d < 4.0 * epsilon) return result;
    direction /= d;
    float cosine = dot(normalize(cross(u, w)), -direction);
    if (cosine <= 0.0 || (s.type != isotropic && dot(s.normal, direction) < 0.0)) return result;
    float lightPdf = source.maps.z * d * d / (uintBitsToFloat(indices.values[2]) * cosine);
    vec3 value = evaluate(s, v, direction, pdf);
    if (pdf > 0.0 && !intersect(origin, direction, d - 2.0 * epsilon, true, blocker))
        result += source.emission.rgb * exp(-camera.skyFog.w * d) * value * (powerHeuristic(lightPdf, pdf) / lightPdf);
    return result;
}

vec3 integrate(vec3 origin, vec3 direction, float farPlane, out vec4 normalDepth, out vec4 albedo)
{
    int mode = int(camera.bouncesAndView >> 16u);
    uint bounces = camera.bouncesAndView & 65535u;
    normalDepth = vec4(0);
    albedo = vec4(1, 1, 1, -1);
    vec3 result = vec3(0), weight = vec3(1);
    float previousPdf = 0.0, travel = 0.0;
    int scattering = 0;
    bool guidePending = true;
    for (uint bounce = 0u; bounce < bounces; bounce++)
    {
        Hit hit;
        // Sample the free-flight distance in a homogeneous medium, including secondary segments.
        bool found = intersect(origin, direction, farPlane, false, hit);
        bool volume = false;
        if (camera.skyFog.w > 0.0 && (mode == 0 || mode == 5 || mode == 6))
        {
            float path = -log(1.0 - randomFloat()) / camera.skyFog.w;
            volume = path < (found ? hit.distance : farPlane);
            if (volume) hit.distance = path;
        }
        if (!found && !volume)
        {
            if (mode == 0 || mode == 5 && scattering <= 1 || mode == 6 && scattering > 1)
                result += weight * camera.skyFog.rgb;
            break;
        }
        travel += hit.distance;
        vec3 position = origin + direction * hit.distance;
        Surface s;
        if (volume)
            s = Surface(position, vec3(0), -direction, vec3(0.9), vec3(0), 1.0, 1.0, 0.0, isotropic, true);
        else s = shading(hit, position, direction, travel / float(camera.size.y));
        vec3 above = position + s.geometric * epsilon;
        if (guidePending)
        {
            guidePending = s.type == mirror;
            normalDepth = vec4(s.normal, travel);
            albedo = vec4(s.color, volume ? -2.0 : float(surfaceId(hit.triangle)));
        }
        if (mode == 1) return s.color;
        if (mode == 2) return s.normal * 0.5 + 0.5;
        if (mode == 3) return vec3(s.roughness);
        if (mode == 4)
        {
            vec2 d = disk();
            vec3 test = basis(s.normal) * vec3(d, sqrt(max(0.0, 1.0 - dot(d, d))));
            Hit occlusion;
            return intersect(above, test, 0.25, true, occlusion) ? vec3(0) : vec3(1);
        }
        if (mode == 7) return vec3(1.0 / (1.0 + travel));
        if (s.lightPower > 0.0)
        {
            float mis = 1.0;
            if (previousPdf > 0.0)
            {
                float cosine = max(dot(s.geometric, -direction), 1e-6);
                float lightPdf = s.lightPower * hit.distance * hit.distance / (uintBitsToFloat(indices.values[2]) * cosine);
                mis = powerHeuristic(previousPdf, lightPdf);
            }
            if (s.entering && (mode == 0 || mode == 5 && scattering <= 1 || mode == 6 && scattering > 1))
                result += weight * s.emission * mis;
            break;
        }
        if (s.type == isotropic || s.type == diffuse || s.type == coated || s.type == metal && s.roughness > 0.0)
        {
            if (mode == 0 || mode == 5 && scattering == 0 || mode == 6 && scattering > 0)
                result += weight * directLight(s, -direction, above);
        }
        vec3 nextDirection;
        weight *= scatter(s, -direction, nextDirection, previousPdf);
        if (previousPdf > 0.0) scattering++;
        if (mode == 5 && scattering > 1) break;
        float survival = max(weight.x, max(weight.y, weight.z));
        if (survival <= 0.0) break;
        if (bounce >= 4u)
        {
            survival = clamp(survival, 0.08, 0.95);
            if (randomFloat() > survival) break;
            weight /= survival;
        }
        direction = nextDirection;
        origin = dot(direction, s.geometric) > 0.0 ? above : position - s.geometric * epsilon;
        farPlane = 1e5;
    }
    return result;
}

vec3 unproject(vec2 ndc, float z)
{
    vec4 p = camera.inverseVP * vec4(ndc, z, 1);
    return p.xyz / p.w;
}

void main()
{
    // A 2x2 fragment quad can extend past an odd-sized film. Helpers have no history slot.
    if (gl_HelperInvocation) return;
    uvec2 pixel = uvec2(gl_FragCoord.xy);
    if (any(greaterThanEqual(pixel, camera.size))) return;
    uint index = pixel.y * camera.size.x + pixel.x;
    state = (index * 1664525u) ^ (camera.frame * 2246822519u + 3266489917u);
    vec2 jitter = camera.frame == 0u ? vec2(0) : randomPair() + randomPair() - 1.0;
    vec2 ndc = (gl_FragCoord.xy + jitter) * 2.0 / vec2(camera.size) - 1.0;
    vec3 origin = unproject(ndc, 0.0);
    vec3 direction = normalize(unproject(ndc, 0.5) - origin);
    float farPlane = length(unproject(ndc, 1.0) - origin);
    if (camera.directionAperture.w > 0.0)
    {
        vec3 forward = normalize(unproject(vec2(0), 0.5) - unproject(vec2(0), 0.0));
        vec3 focus = origin + direction * (camera.sunFocus.w / dot(forward, direction));
        origin += basis(forward) * vec3(disk() * camera.directionAperture.w, 0);
        direction = normalize(focus - origin);
    }
    vec4 guide, base;
    vec3 value = integrate(origin, direction, farPlane, guide, base);
    if (any(isnan(value)) || any(isinf(value))) value = vec3(0);
    value = min(value, vec3(1000));
    float luma = dot(value, vec3(0.2126, 0.7152, 0.0722));
    vec4 sampleValue = vec4(value, luma * luma);
    if (camera.frame > 0u)
        sampleValue = mix(history.pixels[index].radiance, sampleValue, 1.0 / float(camera.frame + 1u));
    history.pixels[index].radiance = sampleValue;
    if (camera.frame == 0u)
    {
        history.pixels[index].normalDepth = guide;
        history.pixels[index].albedo = base;
    }
    else if (history.pixels[index].albedo.a == base.a)
    {
        // Average the sub-pixel texture footprint separately from lighting.
        history.pixels[index].albedo.rgb = mix(history.pixels[index].albedo.rgb, base.rgb, 1.0 / float(camera.frame + 1u));
    }
    outputColor = vec4(0);
}
