// Keep ufbx ownership, unions and version-specific offsets on this side of the ABI.
// All borrowed views expire with their scene (or the baked animation for key lists).
#include "ufbx/ufbx.h"

#ifdef _WIN32
#define API __declspec(dllexport)
#else
#define API __attribute__((visibility("default")))
#endif

typedef struct {
    ufbx_element_list elements;
    ufbx_connection_list links;
    ufbx_texture_file_list files;
    ufbx_dom_node *root;
    double fps;
    uint32_t version;
    uint32_t node_count;
} scene_info;

API ufbx_scene *fbx_open(const void *bytes, size_t size, scene_info *out, char *message, size_t capacity)
{
    ufbx_load_opts opts = { 0 };
    opts.file_format = UFBX_FILE_FORMAT_FBX;
    opts.retain_dom = true;
    opts.retain_vertex_attrib_w = true;
    opts.generate_missing_normals = true;
    opts.normalize_normals = true;
    opts.load_external_files = false;
    opts.node_depth_limit = 128;
    opts.temp_allocator.memory_limit = 256u << 20;
    opts.result_allocator.memory_limit = 512u << 20;
    opts.target_axes = ufbx_axes_right_handed_y_up;
    opts.target_unit_meters = 1.0;
    opts.target_camera_axes = ufbx_axes_right_handed_y_up;
    opts.target_light_axes = ufbx_axes_right_handed_y_up;
    opts.inherit_mode_handling = UFBX_INHERIT_MODE_HANDLING_HELPER_NODES;
    opts.geometry_transform_handling = UFBX_GEOMETRY_TRANSFORM_HANDLING_HELPER_NODES;
    ufbx_error error;
    ufbx_scene *s = ufbx_load_memory(bytes, size, &opts, &error);
    if (!s) {
        ufbx_format_error(message, capacity, &error);
        return NULL;
    }
    *out = (scene_info){ s->elements, s->connections_src, s->texture_files, s->dom_root,
        s->settings.frames_per_second, s->metadata.version, (uint32_t)s->nodes.count };
    return s;
}

API void fbx_close(ufbx_scene *s) { ufbx_free_scene(s); }

typedef struct {
    ufbx_string name;
    ufbx_dom_node *dom;
    uint32_t type, id, index;
} element_info;

API void fbx_element(const ufbx_element *e, element_info *out)
{
    *out = (element_info){ e->name, e->dom_node, e->type, e->element_id, e->typed_id };
}

API uint32_t fbx_id(const ufbx_element *e) { return e ? e->element_id : UINT32_MAX; }

typedef struct {
    ufbx_transform local;
    ufbx_material_list materials;
    uint32_t parent, mesh, camera, light, bone, visible;
} node_info;

API void fbx_node(const ufbx_node *n, node_info *out)
{
    *out = (node_info){ n->local_transform, n->materials, n->parent ? n->parent->typed_id : UINT32_MAX,
        fbx_id((ufbx_element*)n->mesh), fbx_id((ufbx_element*)n->camera), fbx_id((ufbx_element*)n->light),
        fbx_id((ufbx_element*)n->bone), n->visible };
}

typedef struct { size_t corners, indices, parts; } mesh_info;
typedef struct { float x, y, z, nx, ny, nz, u, v; } vertex;
typedef struct { uint32_t count, slot; } part;

API void fbx_mesh(const ufbx_mesh *m, mesh_info *out)
{
    *out = (mesh_info){ m->num_indices, m->num_triangles * 3, m->material_parts.count };
}

// Compact corners in place. Preserve the original control point for skin and morph correspondence.
API size_t fbx_geometry(const ufbx_mesh *m, vertex *v, uint32_t *points, uint32_t *remap,
    uint32_t *indices, part *parts)
{
    if (!m->vertex_position.exists || !m->vertex_normal.exists || m->vertex_indices.count != m->num_indices) return 0;
    for (size_t i = 0; i < m->num_indices; ++i) {
        ufbx_vec3 p = ufbx_get_vertex_vec3(&m->vertex_position, i);
        ufbx_vec3 n = ufbx_get_vertex_vec3(&m->vertex_normal, i);
        ufbx_vec2 uv = { 0 };
        if (m->vertex_uv.exists) uv = ufbx_get_vertex_vec2(&m->vertex_uv, i);
        v[i] = (vertex){ (float)p.x, (float)p.y, (float)p.z, (float)n.x, (float)n.y, (float)n.z,
            (float)uv.x, m->vertex_uv.exists ? (float)(1.0 - uv.y) : 0 };
        points[i] = m->vertex_indices.data[i];
    }
    ufbx_vertex_stream streams[2] = {
        { v, m->num_indices, sizeof(vertex) }, { points, m->num_indices, sizeof(uint32_t) },
    };
    ufbx_allocator_opts alloc = { 0 };
    alloc.memory_limit = 128u << 20;
    size_t unique = ufbx_generate_indices(streams, 2, remap, m->num_indices, &alloc, NULL);
    if (!unique) return 0;
    size_t cursor = 0;
    for (size_t i = 0; i < m->material_parts.count; ++i) {
        const ufbx_mesh_part *p = &m->material_parts.data[i];
        size_t first = cursor;
        for (size_t j = 0; j < p->face_indices.count; ++j) {
            ufbx_face face = m->faces.data[p->face_indices.data[j]];
            if (face.num_indices < 3) continue;
            size_t left = m->num_triangles * 3 - cursor;
            size_t count = 3u * (size_t)ufbx_triangulate_face(indices + cursor, left, m, face);
            if (count > left || !count) return 0;
            for (size_t k = 0; k < count; ++k) {
                uint32_t corner = indices[cursor];
                if (corner >= m->num_indices) return 0;
                indices[cursor++] = remap[corner];
            }
        }
        parts[i] = (part){ (uint32_t)(cursor - first), p->index };
    }
    return cursor == m->num_triangles * 3 ? unique : 0;
}

typedef struct {
    ufbx_string relative, absolute;
    ufbx_blob content;
} media_info;

API void fbx_file(const ufbx_scene *s, size_t index, media_info *out)
{
    const ufbx_texture_file *f = &s->texture_files.data[index];
    *out = (media_info){ f->relative_filename, f->absolute_filename, f->content };
}

API void fbx_media(const ufbx_element *e, media_info *out)
{
    *out = (media_info){ 0 };
    if (e->type == UFBX_ELEMENT_VIDEO) {
        ufbx_video *v = (ufbx_video*)e;
        *out = (media_info){ v->relative_filename, v->absolute_filename, v->content };
    } else if (e->type == UFBX_ELEMENT_AUDIO_CLIP) {
        ufbx_audio_clip *a = (ufbx_audio_clip*)e;
        *out = (media_info){ a->relative_filename, a->absolute_filename, a->content };
    } else if (e->type == UFBX_ELEMENT_CACHE_FILE) {
        ufbx_cache_file *c = (ufbx_cache_file*)e;
        out->relative = c->relative_filename;
        out->absolute = c->absolute_filename;
    }
}

typedef struct {
    ufbx_vec3 color, emission;
    double opacity, roughness, metalness;
    ufbx_material_texture_list textures;
} material_info;

API void fbx_material(const ufbx_material *m, material_info *out)
{
    const ufbx_material_pbr_maps *p = &m->pbr;
    ufbx_vec3 c = p->base_color.has_value ? p->base_color.value_vec3 : (ufbx_vec3){ 1, 1, 1 };
    ufbx_vec3 e = p->emission_color.value_vec3;
    double f = p->base_factor.has_value ? p->base_factor.value_real : 1;
    double g = p->emission_factor.has_value ? p->emission_factor.value_real : 1;
    *out = (material_info){ { c.x*f, c.y*f, c.z*f }, { e.x*g, e.y*g, e.z*g },
        p->opacity.has_value ? p->opacity.value_real : 1,
        p->roughness.has_value ? p->roughness.value_real : 0.5, p->metalness.value_real, m->textures };
}

typedef struct {
    ufbx_string uv;
    ufbx_texture_list files;
    uint32_t file, video, u, v;
} texture_info;

API void fbx_texture(const ufbx_texture *t, texture_info *out)
{
    *out = (texture_info){ t->uv_set, t->file_textures, t->has_file ? t->file_index : UINT32_MAX,
        fbx_id((ufbx_element*)t->video), t->wrap_u, t->wrap_v };
}

API ufbx_baked_anim *fbx_bake(const ufbx_anim_stack *stack, char *message, size_t capacity)
{
    ufbx_bake_opts opts = { 0 };
    opts.temp_allocator.memory_limit = 128u << 20;
    opts.result_allocator.memory_limit = 256u << 20;
    opts.key_reduction_enabled = true;
    opts.key_reduction_rotation = true;
    ufbx_error error;
    ufbx_baked_anim *a = ufbx_bake_anim(stack->element.scene, stack->anim, &opts, &error);
    if (!a) ufbx_format_error(message, capacity, &error);
    return a;
}

API void fbx_unbake(ufbx_baked_anim *a) { ufbx_free_baked_anim(a); }

typedef struct {
    ufbx_matrix inverse_bind, bind_world;
    ufbx_uint32_list vertices;
    ufbx_real_list weights;
    uint32_t bone;
} cluster_info;

API void fbx_cluster(const ufbx_skin_cluster *c, cluster_info *out)
{
    *out = (cluster_info){ c->geometry_to_bone, c->bind_to_world, c->vertices, c->weights,
        fbx_id((ufbx_element*)c->bone_node) };
}

typedef struct {
    ufbx_uint32_list vertices;
    ufbx_vec3_list positions, normals;
    ufbx_real_list weights;
} shape_info;

API double fbx_blend(const ufbx_blend_channel *c, ufbx_blend_keyframe_list *keys)
{
    *keys = c->keyframes;
    return c->weight;
}

API void fbx_shape(const ufbx_blend_shape *s, shape_info *out)
{
    *out = (shape_info){ s->offset_vertices, s->position_offsets, s->normal_offsets, s->offset_weights };
}

typedef struct { double fov, near_z, far_z, aspect, ortho, focal; uint32_t projection; } camera_info;
API void fbx_camera(const ufbx_camera *c, camera_info *out)
{
    *out = (camera_info){ c->field_of_view_deg.y, c->near_plane, c->far_plane, c->aspect_ratio,
        c->orthographic_extent, c->focal_length_mm, c->projection_mode };
}

typedef struct { ufbx_vec3 color, direction; double intensity, inner, outer; uint32_t type, shadows; } light_info;
API void fbx_light(const ufbx_light *l, light_info *out)
{
    *out = (light_info){ l->color, l->local_direction, l->intensity, l->inner_angle,
        l->outer_angle, l->type, l->cast_shadows };
}
