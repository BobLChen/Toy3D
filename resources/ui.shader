Shader "Toy3D/UI"
{
    Pass "Canvas"
    {
        #pragma multi_compile _ UI_DEPTH

        Vertex
        {
            layout(push_constant, std430) uniform Panel { mat4 transform; } panel;
            layout(location = 0) in vec2 position;
            layout(location = 1) in vec2 texcoord;
            layout(location = 2) in uint style;
            layout(location = 0) out vec2 point;
            layout(location = 1) out vec2 uv;
            layout(location = 2) flat out uint item;
            #ifdef UI_DEPTH
            layout(location = 3) out vec4 clip;
            #endif

            void main()
            {
                point = position;
                uv = texcoord;
                item = style;
                gl_Position = panel.transform * vec4(position, 0, 1);
                #ifdef UI_DEPTH
                clip = gl_Position;
                #endif
            }
        }

        Fragment
        {
            struct Style
            {
                vec4 box;
                vec4 clipRect;
                vec4 parameters;
                uvec4 paint; // RGBA8 stops, primitive kind, one-based mask link.
            };
            layout(location = 0) in vec2 point;
            layout(location = 1) in vec2 uv;
            layout(location = 2) flat in uint item;
            layout(set = 0, binding = 0) uniform sampler2D atlas;
            layout(set = 0, binding = 1, std430) readonly buffer Styles { Style items[]; } styles;
            layout(set = 0, binding = 2) uniform sampler2D maskImage;
            #ifdef UI_DEPTH
            layout(location = 3) in vec4 clip;
            layout(set = 1, binding = 0) uniform sampler2D sceneDepth;
            #endif
            layout(location = 0) out vec4 color;

            vec4 linearColor(vec4 c)
            {
                vec3 rgb = mix(c.rgb / 12.92, pow((c.rgb + 0.055) / 1.055, vec3(2.4)), greaterThan(c.rgb, vec3(0.04045)));
                // Preserve exact endpoints even if the device's pow approximation exceeds one.
                return vec4(mix(rgb, c.rgb, greaterThanEqual(c.rgb, vec3(1.0))), c.a);
            }

            float roundedBox(vec4 box, float radius)
            {
                vec2 q = abs(point - box.xy) - box.zw + radius;
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
            }

            float glyphCoverage(float spread, float texels)
            {
                vec4 sampleValue = textureLod(atlas, uv, 0);
                vec3 c = sampleValue.rgb;
                float median = max(min(c.r, c.g), min(max(c.r, c.g), c.b));
                // Alpha is the true SDF for small type. MSDF preserves sharp corners when magnified.
                float distance = mix(median, sampleValue.a, smoothstep(0.75, 1.6, texels));
                float width = max(1.0, 2.0 * spread / max(texels, 0.001));
                return clamp((distance - 0.5) * width + 0.5, 0.0, 1.0);
            }

            void main()
            {
                Style s = styles.items[item];
                float pixel = max(0.0001, max(length(dFdx(point)), length(dFdy(point))));
                vec2 st = uv * vec2(textureSize(atlas, 0));
                float texels = max(length(dFdx(st)), length(dFdy(st)));
                if (any(lessThan(point, s.clipRect.xy)) || any(greaterThanEqual(point, s.clipRect.zw))) discard;
                #ifdef UI_DEPTH
                vec2 screen = clip.xy / clip.w * 0.5 + 0.5;
                if (gl_FragCoord.z > textureLod(sceneDepth, screen, 0).r) discard;
                #endif

                float coverage = 1.0;
                uint link = s.paint.w;
                for (int i = 0; link != 0 && i < 16; ++i)
                {
                    Style mask = styles.items[link - 1];
                    if (mask.paint.z == 5)
                    {
                        vec2 p = (point - mask.box.xy) / (2.0 * mask.box.zw) + 0.5;
                        coverage *= textureLod(maskImage, p, 0).a;
                    }
                    else coverage *= clamp(0.5 - roundedBox(mask.box, mask.parameters.x) / pixel, 0.0, 1.0);
                    link = mask.paint.w;
                }
                vec4 ink = linearColor(unpackUnorm4x8(s.paint.x));
                uint kind = s.paint.z;
                if (kind == 3) coverage *= glyphCoverage(s.parameters.x, texels);
                else if (kind == 4) ink *= linearColor(textureLod(atlas, uv, 0));
                else if (kind == 1)
                {
                    vec2 a = point - s.box.xy;
                    vec2 b = s.box.zw - s.box.xy;
                    float t = clamp(dot(a, b) / max(dot(b, b), 0.000001), 0.0, 1.0);
                    coverage *= clamp(0.5 - (length(a - b * t) - s.parameters.x) / pixel, 0.0, 1.0);
                }
                else
                {
                    float d = roundedBox(s.box, s.parameters.x);
                    if (kind == 2)
                    {
                        float x = d / s.parameters.y;
                        coverage *= 1.0 / (1.0 + exp(1.7 * x));
                    }
                    else
                    {
                        if (s.parameters.y > 0) d = abs(d) - s.parameters.y * 0.5;
                        coverage *= clamp(0.5 - d / pixel, 0.0, 1.0);
                        if (s.paint.x != s.paint.y)
                        {
                            float t = clamp(dot(point - s.box.xy, s.parameters.zw) + 0.5, 0.0, 1.0);
                            ink = mix(ink, linearColor(unpackUnorm4x8(s.paint.y)), t);
                        }
                    }
                }
                float alpha = coverage * ink.a;
                color = vec4(ink.rgb * alpha, alpha);
            }
        }
    }
}
