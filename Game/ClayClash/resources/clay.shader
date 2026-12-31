Shader "ClayClash/Arena"
{
    Pass "Forward"
    {
        Vertex
        {
            layout(location=0) in vec3 position;
            layout(location=3) in vec4 a0;
            layout(location=4) in vec4 a1;
            layout(location=5) in vec4 a2;
            layout(location=6) in vec4 a3;
            layout(location=7) in vec4 action;
            layout(location=8) in vec2 clockRadius;
            layout(location=9) in vec2 mode;
            layout(location=10) in vec3 camera;
            layout(location=11) in vec4 b0;
            layout(location=12) in vec4 b1;
            layout(location=13) in vec4 b2;
            layout(location=14) in vec4 b3;
            layout(location=15) in float winner;
            layout(push_constant, std430) uniform Scene
            {
                mat4 viewProjection;
                vec4 lightDirection;
                vec4 lightColor;
            } scene;
            layout(location=0) out vec3 direction;
            layout(location=1) out vec2 screen;
            layout(location=2) flat out vec4 eye;
            layout(location=3) flat out vec4 stage;
            layout(location=4) flat out vec4 power;
            layout(location=5) flat out vec4 r0;
            layout(location=6) flat out vec4 r1;
            layout(location=7) flat out vec4 r2;
            layout(location=8) flat out vec4 r3;
            layout(location=9) flat out vec4 u0;
            layout(location=10) flat out vec4 u1;
            layout(location=11) flat out vec4 u2;
            layout(location=12) flat out vec4 u3;
            void main()
            {
                screen = position.xy * 2.;
                gl_Position = vec4(screen, .5, 1.);
                vec4 p = inverse(scene.viewProjection) * vec4(screen, .97, 1.);
                direction = p.xyz / p.w - camera;
                eye = vec4(camera, winner);
                stage = vec4(clockRadius,mode);
                power = action;
                r0=a0; r1=a1; r2=a2; r3=a3;
                u0=b0; u1=b1; u2=b2; u3=b3;
            }
        }

        Fragment
        {
            layout(location=0) in vec3 direction;
            layout(location=1) in vec2 screen;
            layout(location=2) flat in vec4 eye;
            layout(location=3) flat in vec4 stage;
            layout(location=4) flat in vec4 power;
            layout(location=5) flat in vec4 r0;
            layout(location=6) flat in vec4 r1;
            layout(location=7) flat in vec4 r2;
            layout(location=8) flat in vec4 r3;
            layout(location=9) flat in vec4 u0;
            layout(location=10) flat in vec4 u1;
            layout(location=11) flat in vec4 u2;
            layout(location=12) flat in vec4 u3;
            layout(set=0,binding=0) uniform sampler2D grain;
            layout(location=0) out vec4 color;
            const float TAU=6.2831853;
            const vec3 ink=vec3(.086,.074,.19);
            const vec3 coral=vec3(1.,.265,.238);
            const vec3 aqua=vec3(.082,.757,.985);
            const vec3 lemon=vec3(1.,.817,.205);
            const vec3 cream=vec3(1.,.972,.837);
            const vec3 sun=vec3(-.478,.820,.315);
            float sat(float x) {return clamp(x,0.,1.);}
            float sq(float x) {return x*x;}
            float aa(float d,float w) {return 1.-smoothstep(-w,w,d);}
            float hash(float i) {return fract(sin(i*37.4+7.7)*3847.13);}
            float seg(vec2 p,vec2 a,vec2 b)
            {
                vec2 ba=b-a;
                return length(p-a-ba*sat(dot(p-a,ba)/dot(ba,ba)));
            }

            #include "joints.glsl"
            #include "ring.glsl"
            #include "clay.glsl"

            void main()
            {
                red=pose(0.,r0,r1,r2,r3,power.x,power.z);
                blue=pose(1.,u0,u1,u2,u3,power.y,power.w);
                vec3 rd=normalize(direction);
                float far=80.;
                vec3 c=arena(rd,far);
                fighter(rd,far,c,red,red.charge);
                fighter(rd,far,c,blue,blue.charge);
                sticky(rd,far,c);
                float dust=texelFetch(grain,ivec2(gl_FragCoord.xy)&127,0).r-.5;
                c*=1.02-.061*dot(screen,screen);
                color=vec4(pow(clamp(c+dust*.013,0.,1.),vec3(2.2)),1.);
            }
        }
    }
}
