Shader "Toy3D/WestLake"
{
    Pass "Forward"
    {
        Vertex
        {
            layout(location = 0) in vec3 position;
            layout(location = 6) in vec4 origin;
            layout(location = 7) in vec4 target;
            layout(location = 8) in vec2 weather;
            layout(push_constant, std430) uniform Scene
            {
                mat4 viewProjection;
                vec4 lightDirection;
                vec4 lightColor;
            } scene;
            layout(location = 0) out vec3 ray;
            layout(location = 1) flat out vec3 eye;
            layout(location = 2) flat out vec4 pick;
            layout(location = 3) flat out vec2 mode;
            layout(location = 4) out vec2 screen;

            void main()
            {
                screen = position.xy * 2.0;
                gl_Position = vec4(screen, 0.5, 1.0);
                vec4 point = inverse(scene.viewProjection) * vec4(screen, 0.998, 1.0);
                eye = origin.xyz;
                ray = point.xyz / point.w - eye;
                pick = target;
                mode = weather;
            }
        }

        Fragment
        {
            layout(location = 0) in vec3 ray;
            layout(location = 1) flat in vec3 eye;
            layout(location = 2) flat in vec4 pick;
            layout(location = 3) flat in vec2 mode;
            layout(location = 4) in vec2 screen;
            layout(set = 0, binding = 0) uniform sampler2D volume;
            layout(location = 0) out vec4 outputColor;

            const ivec3 extent = ivec3(711,144,684);
            const vec3 sun = vec3(-0.306,0.572,-0.761);
            // Display-referred pigment colours. Light, distance haze and water are applied below.
            const uint palette[35] = uint[](
                0x000000u,0x429b99u,0x84b454u,0x947359u,0x929299u,0x747984u,0xe9cfa0u,0x498743u,0x296849u,0xfe9eb5u,
                0x8cba43u,0x734836u,0xc3915du,0xc8c3aeu,0x9f9d96u,0xeee8d4u,0x354855u,0xb53e2du,0xf1b941u,0xffc651u,
                0x737779u,0x66979fu,0xb97155u,0xece8dau,0x539044u,0xfb7e9au,0x96b650u,0xbe8056u,0x50342cu,0x498c88u,
                0x40404au,0xf3f9fau,0x989595u,0x62844au,0xf6f3e8u);
            vec3 pigment(int index)
            {
                uint rgb = palette[index];
                return vec3(rgb >> 16, (rgb >> 8) & 255u, rgb & 255u) / 255.0;
            }
            float hash(vec3 v)
            {
                vec3 p = fract(v * vec3(.1031,.103,.0973));
                p += dot(p, p.yxz + 33.33);
                return fract((p.x+p.y)*p.z);
            }
            float noise(vec2 p)
            {
                vec2 i=floor(p), q=fract(p);
                q=q*q*(3.-2.*q);
                return mix(mix(hash(vec3(i,2)),hash(vec3(i+vec2(1,0),2)),q.x),
                    mix(hash(vec3(i+vec2(0,1),2)),hash(vec3(i+1.,2)),q.x),q.y);
            }
            bool inside(ivec3 p) { return all(lessThan(uvec3(p), uvec3(extent))); }
            ivec4 fetch(int i)
            {
                return ivec4(texelFetch(volume,ivec2(i&2047,i>>11),0) * 255.0 + 0.5);
            }
            int voxel(ivec3 p, out int span)
            {
                ivec3 block = p >> 3;
                ivec4 h = fetch(block.x + 89 * (block.z + 86 * block.y));
                span = 8;
                if (h.r != 255) return h.r;
                span = 1;
                int i = (p.x&7) + (p.z&7)*8 + (p.y&7)*64;
                return fetch(68*2048 + (h.g+256*h.b)*128 + (i>>2))[i&3];
            }
            float solid(ivec3 p)
            {
                if (!inside(p)) return 0.;
                int span;
                int k = voxel(p, span);
                return (k > 1 && (k<24 || k>26)) ? 1. : 0.;
            }
            struct Hit { float dist; ivec3 cell; vec3 normal; int tile; };
            Hit trace(vec3 start, vec3 dir, float limit, int iterations, bool skipWater)
            {
                vec3 inv = mix(vec3(-1.0),vec3(1.0),step(vec3(0.),dir)) / max(abs(dir),vec3(.000001));
                vec3 side = step(vec3(0.),dir);
                vec3 n = vec3(0.,1.,0.);
                ivec3 p=ivec3(floor(start));
                float t=0.;
                for (int j=0; j<iterations && t<limit; ++j)
                {
                    if (!inside(p)) break;
                    int span;
                    int k=voxel(p,span);
                    if (k>0 && (!skipWater || k!=1))
                    {
                        if (k<24 || k>26) return Hit(t,p,n,k);
                        // A lily pad floats as a thin leaf on the lake instead of a metre-high cube.
                        float level = k==24 ? .055 : .52;
                        vec3 point=start+dir*t-vec3(p);
                        if (point.y<level) return Hit(t,p,n,k);
                        if (dir.y<-.001)
                        {
                            float drop=(level-point.y)/dir.y;
                            vec2 f=point.xz+dir.xz*drop;
                            if (all(greaterThanEqual(f,vec2(0))) && all(lessThan(f,vec2(1))))
                                return Hit(t+drop,p,vec3(0,1,0),k);
                        }
                    }
                    vec3 base = vec3(p & ivec3(-span));
                    vec3 boundary = base + side * float(span);
                    vec3 d = mix(vec3(1e10),(boundary - start) * inv,greaterThan(abs(dir),vec3(.000001)));
                    t = min(d.x,min(d.y,d.z));
                    // Explicitly cross the exit plane, even when a grazing ray rounds
                    // back into the same cell. Step all tied axes at corners.
                    p = clamp(ivec3(floor(start+dir*t)),ivec3(base),ivec3(base)+ivec3(span-1));
                    p = mix(p,ivec3(boundary+side)-ivec3(1),lessThanEqual(d,vec3(t)));
                    n = d.x<=min(d.y,d.z) ? vec3(-sign(dir.x),0,0) :
                        d.y<=d.z ? vec3(0,-sign(dir.y),0) : vec3(0,0,-sign(dir.z));
                }
                return Hit(limit,ivec3(-1),vec3(0),0);
            }
            vec3 horizon()
            {
                return mix(mix(vec3(.99,.906,.74),vec3(.87,.925,.97),mode.x),vec3(1.,.632,.46),mode.y);
            }
            vec3 sky(vec3 dir)
            {
                float h = max(0.,dir.y);
                vec3 haze = horizon();
                vec3 blue = mix(vec3(.235,.61,.846),vec3(.53,.65,.77),mode.x);
                blue = mix(blue, vec3(.19,.28,.51),mode.y);
                vec3 color = mix(haze,blue,1.-exp(-h*3.6));
                float angle = dot(dir,normalize(vec3(-.34,.29-mode.y*.16,-.855)));
                color += vec3(1.,.72,.37)*(.48*pow(max(0.,angle),24.)+1.8*smoothstep(.9979,.9985,angle));
                if (dir.y > .04)
                {
                    vec2 p=dir.xz/(dir.y+.06)*vec2(2.6,4.)+vec2(pick.w*.014,1.);
                    float f=noise(p)+.34*noise(p*2.8)+.12*noise(p*7.);
                    color=mix(color,mix(vec3(1.,.98,.89),vec3(1.,.73,.61),mode.y),
                        smoothstep(.68,.94,f)*smoothstep(.04,.25,h)*.72);
                }
                for (int i=0;i<3;++i)
                {
                    vec2 u = dir.xz*5.5+float(i)*18.;
                    float ridge=.014+.066*noise(u)+.052*noise(u*2.15)+.01*noise(u*9.)-.029*i;
                    color=mix(color,mix(vec3(.42,.61,.63),haze,.75-.16*i),1.-smoothstep(ridge-.001,ridge+.002,dir.y));
                }
                if (dir.y < 0.)
                {
                    // Continue the silhouette of the wooded north shore beyond the playable area.
                    float distance = max(eye.y-15.,1.)/max(-dir.y,.001);
                    vec2 p = eye.xz+dir.xz*distance;
                    float land = 1.-smoothstep(55.,260.,p.y+.16*p.x);
                    vec2 q = floor(p*.5)*.04;
                    float canopy = noise(q)+.36*noise(q*4.)+.16*hash(vec3(q,3.));
                    vec3 hills = mix(vec3(.21,.405,.34),vec3(.52,.71,.54),canopy*.72);
                    hills = mix(hills,vec3(.8,.87,.9),mode.x*.52);
                    vec3 water = mix(vec3(.21,.57,.62),haze,.2+.38*noise(q*.17));
                    vec3 farColor = mix(water,hills,land)*mix(vec3(1.),vec3(.77,.59,.64),mode.y);
                    color=mix(color,farColor,smoothstep(0.,.19,-dir.y)*exp(-distance*.00087));
                }
                return color;
            }
            vec3 face(Hit hit, vec3 point, bool detail)
            {
                int k=hit.tile;
                vec3 n=hit.normal;
                vec3 p=point-vec3(hit.cell);
                vec2 uv=abs(n.x)>.5 ? p.zy : abs(n.y)>.5 ? p.xz : p.xy;
                vec3 albedo=pigment(k);
                float seed=hash(vec3(hit.cell));
                if (k==2 && n.y<.5 && p.y<.82) albedo=pigment(3);
                float grain=hash(floor(uv.xyx*vec3(10.,10.,0.))+vec3(hit.cell));
                vec2 e=min(uv,1.-uv);
                float edge=min(e.x,e.y);
                float pix=1.-smoothstep(33.,90.,hit.dist);
                albedo*=.93+.14*seed+pix*(grain-.5)*.135;
                if (k==5 || k==13 || k==14 || k==15 || k==16 || k==22 || k==12)
                {
                    float joint = 1.-smoothstep(.007,.023,edge);
                    if (k==5 || k==22 || k==12 || k==16)
                    {
                        vec2 tile=fract(vec2(uv.x+.5*floor(uv.y*2.),uv.y*2.));
                        joint=max(joint,1.-smoothstep(.01,.04,min(tile.x,tile.y)));
                    }
                    albedo*=1.-joint*.22*pix;
                }
                if (k==11 && n.y==0.) albedo*=.9+.15*hash(vec3(floor(uv.x*8.),0.,seed));
                if (k==24 && seed>.90 && length(uv-.5)<.28) albedo=vec3(1.,.686,.764);
                float ao=1.;
                float lit=max(dot(n,sun),0.);
                if (detail && lit>0.)
                {
                    Hit shadow=trace(point+n*.008, sun,54.,58,true);
                    if (shadow.tile!=0) lit*=.08;
                }
                if (detail && hit.dist<100.)
                {
                    ivec3 a = ivec3(0,0,1), b = ivec3(0,1,0);
                    if (abs(n.x)<.5) a=ivec3(1,0,0);
                    if (abs(n.y)>.5) b=ivec3(0,0,1);
                    if (uv.x<.5) a=-a;
                    if (uv.y<.5) b=-b;
                    ivec3 adj=hit.cell+ivec3(n);
                    vec2 f=max(vec2(0.),1.-2.*e);
                    ao-=.24*(solid(adj+a)*f.x+solid(adj+b)*f.y+.6*solid(adj+a+b)*f.x*f.y);
                    ao+=.07*(1.-smoothstep(.0,.052,edge))*pix;
                }
                bool foliage = k>=7 && k<=10;
                if (foliage) lit+=.11;
                if (mode.x>.5 && (foliage || k==2 || k==16 || k==13 || k==14 || k==26 || k==20))
                    albedo=mix(albedo,vec3(.93,.966,.99),smoothstep(.76,.96,p.y+seed*.12));
                vec3 ambient=vec3(.655,.727,.82)*(.85+.15*n.y);
                vec3 direct=vec3(.66,.544,.36);
                vec3 col=albedo*ao*(ambient+lit*direct);
                col*=mix(vec3(1.),vec3(.76,.655,.735)+vec3(.56,.21,.03)*lit,mode.y);
                if (k==19) col=vec3(1.,.79,.31)+.25*grain;
                if (k==21) col=mix(col,vec3(.81,.94,1.),.25);
                if (k==18) col+=vec3(.18,.12,.03);
                if (detail && all(equal(hit.cell,ivec3(pick.xyz))))
                    col=mix(col,vec3(1.,.9,.56), .11+.83*(1.-smoothstep(.016,.029,edge)));
                float fog=1.-exp(-max(0.,hit.dist-12.)*(.0026+.0013*mode.x));
                return mix(col,mix(vec3(.64,.81,.84),horizon(),.32+.38*mode.y),fog);
            }
            vec3 lake(vec3 p, vec3 dir, float distance)
            {
                float t=pick.w;
                vec2 grid=floor(p.xz*9.)/9.;
                float wave=sin(grid.x*2.6+grid.y*1.6+1.48*t)+.6*sin(grid.y*4.8-grid.x*1.3+1.7*t);
                float ripple=noise(grid*vec2(1.2,4.)-vec2(.7,.46)*t);
                vec3 n=normalize(vec3(.014*wave,1.,.046*(ripple-.5)+.012*wave));
                vec3 reflection=reflect(dir,n);
                reflection.y=abs(reflection.y);
                Hit image=trace(p+vec3(0,.02,0),reflection,450.,125,true);
                vec3 reflected=image.tile==0 ? sky(reflection) : face(image,p+vec3(0,.02,0)+reflection*image.dist,false);
                vec3 deep=mix(vec3(.10,.46,.477),vec3(.27,.706,.651),.38+.36*noise(p.xz*.16));
                deep=mix(deep,vec3(.14,.31,.44),mode.y*.84);
                float fresnel=.28+.58*pow(1.-abs(dir.y),2.);
                float sparkle=pow(max(0.,dot(reflection,normalize(vec3(-.34,.29-mode.y*.16,-.855)))),90.);
                vec3 color=mix(deep,reflected,fresnel)+.055*(ripple-.45)+.014*wave;
                color+=vec3(.97,.79,.43)*sparkle*(.28+smoothstep(.72,.92,ripple));
                return mix(color,horizon(),1.-exp(-distance*.0012));
            }
            void main()
            {
                vec3 dir=normalize(ray);
                int span;
                bool submerged=eye.y<15. && voxel(ivec3(eye),span)==1;
                Hit hit=trace(eye,dir,920.,270,submerged);
                vec3 point=eye+dir*hit.dist;
                vec3 color;
                if (hit.tile==0) color=sky(dir);
                else if (hit.tile==1) color=lake(point,dir,hit.dist);
                else color=face(hit,point,true);
                if (submerged) color=mix(color,vec3(.055,.39,.43),1.-exp(-hit.dist*.116));
                if (mode.x>.5)
                {
                    for (int layer=0;layer<2;layer++)
                    {
                        vec2 st=screen*vec2(32.,20.)*(1.+.7*layer)+vec2(pick.w*1.7,-pick.w*(5.+layer));
                        vec2 p=floor(st);
                        float rnd=hash(vec3(p,1.+layer));
                        vec2 snow=fract(st)-vec2(.5+.28*sin(rnd*85.+pick.w),.5);
                        color+=.55*(1.-smoothstep(.028,.087,length(snow)))*step(.85,rnd);
                    }
                }
                color*=1.03-.052*dot(screen,screen);
                outputColor=vec4(pow(clamp(color,0.,1.),vec3(2.2)),1.);
            }
        }
    }
}
