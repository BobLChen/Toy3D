const uint PARTICLE_BASE = 65536u;
const uint GPU_COUNT = 8192u;
const uint SPRAY_COUNT = 1024u;
const uint SPRITE_BASE = 98304u;
const uint TILE_BASE = DEBUG_MAP + 65536u;
uint tileStart(ivec2 tile)
{
    uint width = (uint(scene.size.x)+15u)/16u;
    return TILE_BASE+97u*(uint(tile.x)+uint(tile.y)*width);
}
