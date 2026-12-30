struct VertexData
{
    vec4 positionKind;
    vec4 normalBlend;
    vec4 tint;
    vec4 aux;
};

ivec2 corner(uint index)
{
    const ivec2 quad[6] = ivec2[6](ivec2(0,0), ivec2(0,1), ivec2(1,0), ivec2(1,0), ivec2(0,1), ivec2(1,1));
    return quad[index % 6u];
}

// Both mesh and vertex pipelines use the same cluster and per-blade motion.
VertexData grass(Item item, uint vertex)
{
    float blade = float(vertex / 3u);
    int k = int(vertex % 3u);
    float tip = k == 2 ? 1.0 : 0.0;
    float h = item.shape.x * (1.0-smoothstep(37.0,43.0,length(item.bounds.xyz-scene.eyeTime.xyz)));
    float yaw = item.shape.y + blade * 2.4;
    vec2 axis = vec2(cos(yaw), sin(yaw));
    vec3 p = item.bounds.xyz;
    p.y -= item.shape.z + 0.1;
    p.xz += h * axis * (0.1 + blade * 0.07);
    p.xz += vec2(-axis.y,axis.x) * (k == 0 ? -0.034 : (k == 1 ? 0.034 : 0.0));
    float phase = dot(p.xz + scene.origin.xz, vec2(0.81,0.63)) + scene.eyeTime.w * 3.2;
    vec2 wind = clamp(scene.wind.xy,vec2(-3),vec2(3)) * h * tip * 0.07;
    vec2 motion = wind * (sin(phase - scene.origin.w * 3.2) - sin(phase));
    p.xz += tip * axis * h * 0.26 + wind * (1.0 + sin(phase));
    p.y += h * tip * (0.66 + 0.55 * hash(vec2(blade,item.color.a)));
    vec3 n = normalize(vec3(axis.x, 1.4, axis.y));
    vec3 c = item.color.rgb * mix(vec3(0.32), vec3(1.6,1.4,1.1),tip) * (0.75+item.color.a*0.6);
    return VertexData(vec4(p,4), vec4(n,0), vec4(c,0), vec4(0,0,motion));
}

VertexData geometry(Item item, uint kind, uint index)
{
    if (kind == 4u) return grass(item, index);
    float scale = item.shape.x;
    vec3 p = item.bounds.xyz;
    vec3 n = vec3(0,1,0);
    float blend = 0.0;
    vec4 tint = vec4(item.color.rgb,0);
    vec4 aux = vec4(0);
    ivec2 q = corner(index);
    uint face = index / 6u;
    if (kind == 0u)
    {
        ivec2 grid = ivec2(face % 32u, face / 32u) + q;
        float skirt = 0.0;
        if (face >= 1024u)
        {
            uint edge = (face - 1024u) / 32u;
            int along = int(face % 32u) + q.x;
            int end = (edge & 1u) == 0u ? 0 : 32;
            grid = edge < 2u ? ivec2(end,along) : ivec2(along,end);
            skirt = float(q.y) * scale * 0.1;
        }
        vec4 page = pages.texels[pageSlot(uint(item.shape.z)) * PAGE_TEXELS + uint(grid.y * 33 + grid.x)];
        p.xz += (vec2(grid) / 32.0 - 0.5) * scale;
        p.y = page.x - skirt;
        n = normalize(vec3(-page.y,1,-page.z));
        blend = page.a;
        aux = vec4(vec2(grid),item.shape.yz);
    }
    else if (kind == 1u)
    {
        float yaw = (float(face % 8u) + q.x) * (PI / 4.0) + item.shape.y;
        float pitch = (float(face / 8u) + q.y - 2.0) * (PI / 4.0);
        vec3 d = vec3(cos(pitch)*cos(yaw), sin(pitch), cos(pitch)*sin(yaw));
        float r = 0.74 + 0.3 * hash(floor(d.xz*5.0 + 0.5) + item.color.a);
        n = normalize(d * vec3(1,1.4,0.8));
        p += d * r * scale * vec3(1,0.78,1.1);
        tint.rgb *= 0.64 + 0.74 * item.color.a;
    }
    else if (kind == 2u)
    {
        int layer = int(face / 8u);
        float yaw = (float(face % 8u) + q.x) * (PI / 4.0) + item.shape.y + layer * 1.31;
        vec2 dir = vec2(cos(yaw), sin(yaw));
        float irregular = hash(floor(dir * 10.0) + item.color.a);
        float t = float(q.y);
        float height = 0.012 + layer * 0.108 + (1.0-t) * 0.065 * irregular + t * 0.341;
        float radius = (0.242 - layer * 0.028) * (1.0 - t) * (0.63 + 0.64 * irregular);
        float fork = float((int(face)+q.x)&1);
        radius *= 0.71 + 0.4*fork;
        height += (1.0-t)*(0.032-0.052*fork);
        tint.rgb *= (0.58 + height * 0.53) * (0.67 + item.color.a * 0.65);
        if (layer == 0)
        {
            height = -0.08 + t * 0.93;
            radius = 0.023 - 0.014 * t;
            tint.rgb = vec3(0.11,0.048,0.024);
        }
        p.y += scale * height - item.shape.z;
        p.xz += dir * radius * scale;
        n = normalize(vec3(dir.x,layer == 0 ? 0 : 0.52,dir.y));
        aux.xy = vec2(yaw, t);
    }
    else if (kind == 3u)
    {
#ifdef SHADOW
        vec2 axis=scene.sun.xz*(scene.sun.y>=0.0 ? 1.0 : -1.0);
#else
        vec2 axis = scene.eyeTime.xz - p.xz;
#endif
        vec3 facing = dot(axis,axis) > 1e-8 ? normalize(vec3(axis.x,0,axis.y)) : vec3(0,0,1);
        if (!enabled(F_Billboard)) facing = vec3(sin(item.shape.y),0,cos(item.shape.y));
        vec3 right = vec3(facing.z,0,-facing.x);
        p += scale * ((q.x - 0.5) * 0.64 * right + vec3(0,(q.y-0.5)*1.1-0.03,0));
        n = facing;
        blend=fract((atan(facing.x,facing.z)+item.shape.y)/(2.0*PI))*8.0;
        tint.rgb *= 0.64 + item.color.a * 0.68;
        aux.xy = vec2(q);
    }
    else
    {
        Point point = beacon.vertices[index];
        p += point.position.xyz - vec3(0,6,0);
        n = point.normal.xyz;
        tint = point.color;
    }
#ifndef IMPOSTOR_BAKE
    if (kind == 2u || kind == 3u)
    {
        float height = saturate((p.y-item.bounds.y+item.shape.z)/scale);
        float phase = dot(item.bounds.xz+scene.origin.xz,vec2(0.17,0.31))+scene.eyeTime.w*1.7;
        vec2 bend = clamp(scene.wind.xy,vec2(-8),vec2(8)) * height*height*scale*0.004;
        p.xz += (1.0+sin(phase))*bend;
        aux.zw = (sin(phase-scene.origin.w*1.7)-sin(phase))*bend;
        vec3 delta=item.bounds.xyz-scene.eyeTime.xyz;
        float distanceToEye=length(delta);
        float overhead=smoothstep(0.75,0.87,abs(delta.y)/max(0.001,distanceToEye));
        tint.a=enabled(F_Impostor) ? smoothstep(47.0,59.0,distanceToEye)*(1.0-overhead) : 0.0;
    }
#endif
    return VertexData(vec4(p,kind), vec4(n,blend), tint, aux);
}
