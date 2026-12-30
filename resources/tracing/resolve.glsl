// Keep the original contrast curve in display space. The target itself performs the final sRGB conversion.
vec3 filmic(vec3 linearRGB)
{
    vec3 x = max(linearRGB - 0.004, 0.0);
    vec3 y = (x * (6.2 * x + 0.5)) / (x * (6.2 * x + 1.7) + 0.06);
    return mix(y / 12.92, pow((y + 0.055) / 1.055, vec3(2.4)), greaterThan(y, vec3(0.04045)));
}

const vec3 luma = vec3(0.2126, 0.7152, 0.0722);

// The fourth channel stores uncertainty of the mean. Only the first pass reads raw moments.
vec4 estimate(int id)
{
    if (display.iteration == 0)
    {
        vec4 signal = history.pixels[id].radiance;
        float mean = dot(signal.rgb, luma);
        float variance = max(0.0, signal.a - mean * mean) / max(1.0, float(display.samples) - 1.0);
        if (display.samples < 8u) variance = max(variance, 0.03 + mean * mean);
        return vec4(signal.rgb, variance);
    }
    return (display.iteration & 1) == 1 ? history.pixels[id].ping : history.pixels[id].pong;
}

// Edge-aware à trous wavelets. Grow the stride without losing the full-resolution geometry guides.
vec4 filterLight(ivec2 p, int id)
{
    int stride = 1 << display.iteration;
    vec4 guide = history.pixels[id].normalDepth;
    vec4 base = history.pixels[id].albedo;
    vec4 center = estimate(id);
    if (guide.w <= 0.0) return center;
    float total = 1.0;
    vec4 sum = center;
    float middle = dot(center.rgb, luma);
    for (int y = -2; y <= 2; y++)
    for (int x = -2; x <= 2; x++)
    {
        ivec2 q = p + ivec2(x, y) * stride;
        if ((x == 0 && y == 0) || any(lessThan(q, ivec2(0))) || any(greaterThanEqual(q, ivec2(display.size)))) continue;
        int neighbor = q.y * int(display.size.x) + q.x;
        vec4 color = history.pixels[neighbor].albedo;
        if (color.w != base.w) continue;
        vec4 feature = history.pixels[neighbor].normalDepth;
        vec4 other = estimate(neighbor);
        float angle = max(1.0 - dot(guide.xyz, feature.xyz), 0.0);
        float depth = abs(feature.w - guide.w) / (guide.w * float(stride));
        vec3 dc = (color.rgb - base.rgb) / (color.rgb + base.rgb + 0.1);
        // Compare and combine incident lighting, retaining the center texel's material detail.
        vec3 ratio = (base.rgb + 0.035) / (color.rgb + 0.035);
        other.rgb *= clamp(ratio, 0.5, 2.0);
        float error = dot(other.rgb, luma) - middle;
        float variance = center.a + other.a + 0.00001 + 0.0006 * middle * middle;
        float weight = exp(-0.44 * float(x*x+y*y) - 80.0 * angle - 70.0 * depth -
            10.0 * dot(dc, dc) - 0.09 * error * error / variance);
        sum.rgb += other.rgb * weight;
        sum.a += other.a * weight * weight;
        total += weight;
    }
    return vec4(sum.rgb / total, sum.a / (total * total));
}

// Sample a soft halo from bright HDR neighbors before applying the display curve.
vec3 bloom(ivec2 center)
{
    vec3 glow = vec3(0);
    float radius = float(min(display.size.x, display.size.y)) * 0.018;
    for (int i = 0; i < 48; i++)
    {
        float angle = 2.3999632 * float(i);
        vec2 offset = vec2(cos(angle), sin(angle)) * (radius * float(i + 1) / 48.0);
        ivec2 q = clamp(center + ivec2(round(offset)), ivec2(0), ivec2(display.size) - 1);
        vec3 color = estimate(q.y * int(display.size.x) + q.x).rgb;
        float brightness = dot(color, luma);
        glow += color * max(0.0, 1.0 - 1.0 / max(brightness, 0.001));
    }
    return glow / 48.0;
}

void main()
{
    if (gl_HelperInvocation) return;
    ivec2 p = ivec2(gl_FragCoord.xy) - display.offset;
    outputColor = vec4(0.008, 0.009, 0.012, 1.0);
    if (any(lessThan(p, ivec2(0))) || any(greaterThanEqual(p, ivec2(display.size)))) return;
    int id = p.y * int(display.size.x) + p.x;
    if (display.iteration < int(display.denoise))
    {
        vec4 filtered = filterLight(p, id);
        if ((display.iteration & 1) == 0) history.pixels[id].ping = filtered;
        else history.pixels[id].pong = filtered;
        return;
    }
    bool lighting = display.view == 0 || display.view == 5 || display.view == 6;
    vec3 rgb = estimate(id).rgb;
    if (lighting && display.bloom > 0.0) rgb += display.bloom * bloom(p);
    outputColor = vec4(lighting ? filmic(rgb * display.exposure) : rgb, 1.0);
}
