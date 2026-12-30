// Coarse blocks disambiguate a foreground crossing from a discontinuity.
// Refine crossings against the full depth buffer before accepting a hit.
bool march(vec3 start, vec3 dir, float thickness, out ivec2 hit)
{
    float previous = 0.025;
    float stride = 0.085;
    for (int i=0;i<40;i++)
    {
        float t = previous+stride;
        vec3 p = start + dir*t;
        vec4 clip = scene.vp*vec4(p,1.0);
        if (clip.w<0.05) return false;
        vec2 uv = clip.xy/clip.w*0.5+0.5;
        if (any(lessThanEqual(uv,vec2(0))) || any(greaterThanEqual(uv,vec2(1)))) return false;
        float z = clip.z/clip.w;
        uint level = uint(clamp(log2(stride*scene.size.y/clip.w),0.0,5.0));
        float coarseDepth = enabled(F_HiZ) ? pyramid.z[addressOf(level,uv)] : 1.0;
        if (z >= coarseDepth || z >= readZ(uv))
        {
            float low=previous, high=t;
            for (int j=0;j<5;j++)
            {
                float mid = (low+high)*0.5;
                vec4 q = scene.vp * vec4(start+dir*mid,1.0);
                vec2 candidate = q.xy/q.w*0.5+0.5;
                if (q.z/q.w>readZ(candidate)) { high=mid; uv=candidate; }
                else low=mid;
            }
            hit = clamp(ivec2(uv*scene.size.xy),ivec2(0),ivec2(scene.size.xy)-1);
            float delta = length(worldAt(uv,readZ(uv))-(start+dir*high));
            if (delta<thickness+0.018*t) return true;
            if (coarseDepth <= z) return false;
        }
        previous=t;
        stride *= 1.135;
    }
    return false;
}
