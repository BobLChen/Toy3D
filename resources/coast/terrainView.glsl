vec3 terrainView(int kind, vec3 p, vec3 world, vec3 n, vec4 material, vec4 tint, vec4 aux, vec3 albedo)
{
    if (inspecting(F_PCG))
        return kind==1 ? vec3(0.8,0.4,0.13) : kind==2 || kind==3 ? vec3(0.16,0.9,0.31) :
            kind==4 ? vec3(0.53,0.76,0.18) : vec3(0.06);
    if (inspecting(F_FloatingOrigin))
        return vec3(clamp(p.xz/256.0+0.5,0.0,1.0),0.15+0.75*hash(floor(scene.origin.xz/128.0)));
    if (kind!=0) return albedo;
    uint id = uint(round(aux.w));
    float grid = 1.0-smoothstep(0.0,0.5,min(min(aux.x,aux.y),32.0-max(aux.x,aux.y)));
    vec3 tile = vec3(hash(floor(world.xz/(16.0*exp2(aux.z)))),0.45,1.0-aux.z/7.0);
    if (inspecting(F_WorldPartition))
        return enabled(F_WorldPartition) ? mix(tile,vec3(1),grid) : vec3(0.3,0.53,0.73);
    if (inspecting(F_WorldStreaming))
    {
        vec3 state = scene.streaming.z>0.0 ? vec3(0.96,0.51,0.08) :
            enabled(F_WorldStreaming) ? vec3(0.07,0.78,0.53) : vec3(0.46);
        return mix(state*(0.55+0.45*tile.r),vec3(1),grid);
    }
    if (inspecting(F_PVS)) return tint.r < 0.5 ? vec3(1,0.21,0.05) :
        enabled(F_PVS) ? vec3(0.12,0.68,0.51) : vec3(0.42);
    if (inspecting(F_Heightmap))
        return vec3(saturate((world.y+8.0)/40.0),saturate((world.y+4.0)/18.0),1.0-saturate(n.y));
    if (inspecting(F_TerrainLOD))
        return 0.49+0.46*cos(vec3(0,2,4)+aux.z*1.45);
    if (inspecting(F_GeometryClipmap)) return mix(vec3(0.08,0.25+0.1*aux.z,0.8-0.1*aux.z),vec3(1),grid);
    if (inspecting(F_VirtualTexture))
        return vec3(float(id)/448.0,float(pageSlot(id))/352.0,enabled(F_VirtualTexture) ? 0.78 : 0.06);
    if (inspecting(F_RuntimeVirtualTexture))
        return enabled(F_RuntimeVirtualTexture) ? vec3(material.r,material.g,material.a) : vec3(material.r);
    if (inspecting(F_ProceduralGeneration))
        return tint.g>0.5 ? vec3(0.11,0.42,0.86) : enabled(F_ProceduralGeneration) ?
            vec3(0.18,0.88,0.57)*saturate(n.y) : vec3(0.16);
    return albedo;
}
