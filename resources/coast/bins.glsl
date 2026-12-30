const uint PARTICLE_BASE = 65536u;
const uint GPU_COUNT = 8192u;
const uint SPRAY_COUNT = 1024u;
const uint SPRITE_BASE = 98304u;
const uint RIBBON_BASE = 116736u;
// Nine 32-bit summary words index 288 leaf words. Every one of the 9216 possible IDs has one bit.
const uint TILE_WORDS = 298u;
const uint TILE_BASE = DEBUG_MAP + 65536u;
uint tileStart(ivec2 tile)
{
    uint width = (uint(scene.size.x)+15u)/16u;
    return TILE_BASE+TILE_WORDS*(uint(tile.x)+uint(tile.y)*width);
}
