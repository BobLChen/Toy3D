#include "terrainMaterial.glsl"
#include "terrainView.glsl"

vec4 treeTexel(int view,ivec2 p)
{
    ivec2 q=clamp(p,ivec2(0),ivec2(47,95));
    return pages.texels[TREE_BASE+uint(((view&7)*96+q.y)*48+q.x)];
}

vec4 sampleTree(int view,vec2 uv)
{
    vec2 q=uv*vec2(48,96)-0.5;
    ivec2 p=ivec2(floor(q));
    vec2 f=fract(q);
    return mix(mix(treeTexel(view,p),treeTexel(view,p+ivec2(1,0)),f.x),
        mix(treeTexel(view,p+ivec2(0,1)),treeTexel(view,p+1),f.x),f.y);
}

vec4 terrainMaterial(vec2 grid,uint virtualID)
{
    vec2 p=clamp(grid,0.0,32.0);
    uvec2 i=min(uvec2(p),uvec2(31));
    vec2 f=p-vec2(i);
    uint index=ATLAS_TEXELS+pageSlot(virtualID)*PAGE_TEXELS+i.x+i.y*33u;
    return mix(mix(pages.texels[index],pages.texels[index+1u],f.x),
               mix(pages.texels[index+33u],pages.texels[index+34u],f.x),f.y);
}

void main()
{
    vec3 p = positionKind.xyz;
    vec3 world = p + scene.origin.xyz;
    int kind = int(round(positionKind.w));
#ifndef SHADOW
    // Complementary coverage at the same pixel avoids double opacity during the LOD transition.
    if (kind==2 || kind==3)
    {
        float rank = hash(floor(gl_FragCoord.xy));
        if (kind==2 ? rank<tint.a : rank>=tint.a) discard;
    }
#endif
    if (kind == 2 && tint.g>tint.r)
    {
        float branch = noise2(vec2(aux.x*11.0,aux.y*22.0));
        float needles = noise2(world.xz*21.0 + world.y*11.0);
        if (aux.y < 0.02 + 0.22*branch + 0.17*needles) discard;
    }
    vec4 tree=vec4(0);
    if (kind == 3)
    {
        float angle=normalBlend.w;
        int frame=int(floor(angle));
        tree=mix(sampleTree(frame,aux.xy),sampleTree(frame+1,aux.xy),fract(angle));
        if (tree.w<0.42) discard;
        tree.xyz/=tree.w;
    }
    float dissolve = kind==5 ? dissolveMask(world) : 1.0;
    if (kind==5 && removed(dissolve,scene.wind.w)) discard;
#ifndef SHADOW
    vec3 n = normalize(normalBlend.xyz);
    vec3 albedo = tint.rgb;
    vec4 material = vec4(0);
    float roughness = 0.8;
    float metal = kind==5 ? tint.a : 0.0;
    if (kind <= 1)
    {
        vec2 stone = world.xz * 1.7 + world.y * vec2(0.43,3.15);
        float strata = fbm(stone*0.64);
        float bands = sin((world.y+dot(world.xz,vec2(0.32,0.13)))*12.0+strata*8.0);
        strata *= 0.985+0.117*bands;
        float cracks = abs(2.0 * noise2(stone * 3.7) - 1.0);
        float grass = smoothstep(0.1,0.8, normalBlend.a + (strata - 0.5) * 0.84);
        vec3 rock = mix(vec3(0.054,0.051,0.061), vec3(0.38,0.318,0.262), strata * strata * 1.86);
        rock *= 0.76 + 0.28 * smoothstep(0.0, 0.085, cracks);
        if (kind == 1)
        {
            vec3 face = normalize(cross(dFdx(p),dFdy(p)));
            n = normalize(mix(n, face * sign(dot(face,n)), 0.79));
            rock *= tint.rgb * 6.2;
        }
        if (kind==0) material = enabled(F_RuntimeVirtualTexture) ? terrainMaterial(aux.xy,uint(round(aux.w))) :
            groundCover(world.xz,normalBlend.a);
        albedo = mix(rock,material.rgb * (0.71 + strata * 0.78),max(grass,material.a));
        roughness = mix(0.19,0.88,smoothstep(0.1,1.0,world.y - scene.sea.x));
        albedo *= mix(0.42,1.0,roughness);
        vec2 bump = vec2(noise2(stone * 14.0),noise2(stone * 11.0 + 4.1)) - 0.5;
        n = normalize(n + vec3(bump.x,0,bump.y) * (0.36 - 0.21*grass));
        if (scene.counts.y == 11.0 && kind == 0)
            albedo = vec3(fract(aux.z * 0.175), hash(round(aux.zw)), hash(vec2(pageSlot(uint(round(aux.w))),1)));
    }
    if (kind == 3)
    {
        vec3 right=vec3(n.z,0,-n.x);
        n=normalize(n*sqrt(max(0.001,1.0-dot(tree.xy,tree.xy)))+right*tree.x+vec3(0,tree.y,0));
        albedo=tree.z<0.0 ? vec3(0.11,0.048,0.024) : albedo*max(0.35,tree.z);
    }
    if (kind == 2 || kind == 3) albedo *= 0.58 + noise2(world.xy * 25.0 + world.z) * 0.83;
    if (kind == 5)
    {
        albedo *= 0.93 + noise2(world.xy * 17.0 + world.z) * 0.12;
        if (albedo.r>0.4 && albedo.r<1.0)
        {
            float row = floor(world.y*4.5);
            vec2 brick = fract(vec2((world.x+world.z)*1.98+mod(row,2.0)*0.5,world.y*4.5));
            float mortar = 1.0-smoothstep(0.0,0.075,min(brick.x,brick.y));
            albedo *= (1.0-mortar*0.095)*(0.8+0.2*smoothstep(5.3,7.2,world.y));
        }
        if (tint.a<0.1 && tint.b>tint.g && scene.sun.y<0.0)
        {
            metal = -1.0;
            albedo += vec3(0.62,0.217,0.034)*(1.0-smoothstep(-0.09,0.0,scene.sun.y));
        }
        roughness = tint.a > 0.4 || albedo.g > albedo.r ? 0.18 : 0.59;
    }
    if (scene.precipitation.y > 0.0)
    {
        float snow = smoothstep(0.45,0.91,n.y + noise2(world.xz * 2.7) * 0.23) * scene.precipitation.y;
        albedo = mix(albedo,vec3(0.86,0.9,0.95),snow);
    }
    if (scene.precipitation.x > 0.0)
    {
        roughness = mix(roughness,0.115,scene.precipitation.x * saturate(n.y));
        albedo *= 1.0 - 0.35 * scene.precipitation.x;
    }
    albedoRoughness = vec4(albedo,roughness);
    normalMetal = vec4(n,metal);
#ifdef FORWARD
    albedoRoughness.rgb = forwardLight(p,albedoRoughness,normalMetal);
#endif
    if (scene.diagnostic.x>=F_PVS && scene.diagnostic.x<=F_PCG)
        albedoRoughness.rgb = terrainView(kind,p,world,n,material,tint,aux,albedo);
    bool mesh = kind==4 && (scene.diagnostic.z&1u)!=0u;
    bool coarse = cmd.value.z==12u && (scene.diagnostic.z&2u)!=0u;
    if (inspecting(F_MeshShader) || inspecting(F_VRS) || inspecting(F_Grass) || inspecting(F_Foliage) ||
        inspecting(F_Impostor) || inspecting(F_Billboard))
    {
        bool selected = inspecting(F_MeshShader) ? mesh : inspecting(F_VRS) ? coarse :
            inspecting(F_Grass) ? kind==4 : inspecting(F_Foliage) ? (kind==2||kind==3) :
            kind==3 && (!inspecting(F_Billboard) || enabled(F_Billboard));
        albedoRoughness.rgb = selected ? (inspecting(F_Billboard) ? vec3(aux.xy,0.15) : vec3(0.12,0.95,0.49)) :
            vec3(0.04+0.12*saturate(n.y));
    }
    if (inspecting(F_Dissolve)) albedoRoughness.rgb=kind==5 ? dissolveView(dissolve,scene.wind.w) : vec3(0);
    motion = velocity(kind>=2 && kind<=4 ? p + vec3(aux.z,0,aux.w) : p,gl_FragCoord.xy / scene.size.xy);
#endif
}
