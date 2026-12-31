// A contact patch, a heavy drooping core and two soft palms form one surface.
// Local +Z is the direction of the face. Distances are in ring metres.
float egg(vec3 p,vec3 r)
{
    // A gradient-scaled distance keeps the normal continuous in the fillets.
    vec3 q=p/r;
    float k=length(q);
    float core=min(r.x,min(r.y,r.z));
    return (k-1.)*mix(core,k/max(.001,length(q/r)),smoothstep(.42,1.,k));
}
float capsule(vec3 p,vec3 a,vec3 b,float r)
{
    vec3 v=b-a;
    return length(p-a-v*sat(dot(p-a,v)/max(.0001,dot(v,v))))-r;
}
float fuse(float a,float b,float k)
{
    float h=max(k-abs(a-b),0.);
    return min(a,b)-.25*h*h/k;
}

struct Arm
{
    vec3 shoulder;
    vec3 elbow;
    vec3 hand;
    vec3 size;
    float radius;
};
struct Pose
{
    vec3 center;
    vec3 radii;
    vec3 crown;
    vec3 root;
    vec3 tail;
    vec3 pad;
    Arm left;
    Arm right;
    float height;
    float width;
    float team;
    float hurt;
    float cheer;
    float wave;
};

Arm arm(Pose f,float side,vec4 arms,float wind,float grip)
{
    float hit=max(0.,arms.x*side);
    float winding=max(0.,wind*side);
    float guard=arms.y, reach=arms.z, up=max(0.,grip);
    float jab=sat(hit*1.47);
    float t=stage.x*4.4+side*1.73+f.team;
    float h=f.height, w=f.width;
    float gather=max(max(guard,reach),jab);
    float relax=1.-max(max(gather,winding),max(up,f.cheer));
    vec3 shoulder=f.center+vec3(.445*w*side,-.274*h,.065);
    vec3 hand=vec3(side*((.856+.046*sin(t))*w-.49*gather+.108*winding),
        .24+.082*sin(t)+.86*guard+.52*jab+.307*reach+1.04*up+.934*f.cheer,
        .321+.325*guard+.82*hit+.56*reach-.84*winding);
    hand.y+=.27*(h-.64)+winding*.19;
    hand.xz+=f.center.xz*(1.-.65*relax)+f.tail.xz*.18*relax;
    hand.y=max(.13,hand.y);
    vec3 elbow=mix(shoulder,hand,.59);
    elbow.y=max(.14,elbow.y-.22-.12*jab);
    elbow.x+=side*.09;
    vec3 size=vec3(.298,.304,.303)+.049*jab+.083*winding;
    size.xz*=1.+.15*relax;
    size.y*=1.-.265*relax;
    return Arm(shoulder,elbow,hand,size,.205-.043*jab);
}

Pose pose(float team,vec4 bend,vec4 arms,vec4 contact,float wind,float grip)
{
    Pose f;
    float h=bend.z;
    float w=pow(h,-.355);
    float squash=1.-smoothstep(.31,.77,h);
    float held=sat(-grip);
    float d=arms.w;
    f.height=h;
    f.width=w;
    f.team=team;
    f.hurt=contact.w;
    f.wave=contact.w*(1.-contact.w);
    f.cheer=eye.w==team+1.?1.:0.;
    f.center=vec3(bend.x*.78,.865*h,bend.y*.78+.044+d*.27);
    f.radii=vec3(.754*w,.784*h,.679*w);
    f.root=vec3(bend.x*.14,.311*h,bend.y*.14);
    f.tail=vec3(contact.x,.097*h,contact.y);
    f.pad=vec3((.813+.117*squash)*w,.335*h,(.642+.101*squash)*w);
    f.pad.xz*=1.-.24*held;
    f.crown=f.center+vec3(.20*bend.w+mix(-.193,.141,team),h*(.75+.085*bend.w),-.105);
    f.left=arm(f,-1.,arms,wind,grip);
    f.right=arm(f,1.,arms,wind,grip);
    return f;
}
float palm(vec3 p,Arm a)
{
    float d=capsule(p,a.shoulder,a.elbow,a.radius);
    d=fuse(d,capsule(p,a.elbow,a.hand,a.radius*.85),.097);
    return fuse(d,egg(p-a.hand,a.size),.152);
}

float clay(vec3 p,Pose f)
{
    float w=f.width,h=f.height;
    // The compression front travels upwards after landing.
    p.xz*=1.+.25*f.wave*sin(9.*p.y+17.*f.hurt);
    vec3 q=p-f.center;
    float d=egg(q,f.radii);
    d=fuse(d,egg(p-f.root,f.pad),.307);
    // The lower edge pools into several lobes. The back lobe stays put
    // until its anchor releases, then folds back into the body.
    vec3 pad=p-f.root;
    vec3 lobe=vec3(pad.x,p.y-.149*h,pad.z-.454*w-.09*pad.x);
    vec3 foot=vec3(.37*w,.218*h,.361*w);
    d=fuse(d,egg(lobe-vec3(.405*w,0,0),foot),.126);
    d=fuse(d,egg(lobe+vec3(.405*w,0,0),foot),.126);
    vec3 tail=p-f.tail;
    tail.y*=1.88;
    vec3 pull=(f.root-f.tail)*vec3(1.,1.88,1.);
    float skirt=capsule(tail,vec3(0),pull,.224*w);
    skirt=fuse(skirt,egg(tail,vec3(.38*w,.247*h,.385*w)),.088);
    d=fuse(d,skirt,.18);
    // Uneven peaks droop with inertia. They are part of the same gel.
    vec3 tip=p-f.crown;
    float crest=egg(tip,vec3(.225,.215*h,.206));
    if(f.team>.5)
        crest=fuse(crest,egg(tip+vec3(.327,.068*h,.022),vec3(.159,.17*h,.14)),.124);
    d=fuse(d,crest,.186);
    d=fuse(d,palm(p,f.left),.186);
    d=fuse(d,palm(p,f.right),.186);
    return d;
}


vec3 face(vec3 col,vec3 p,vec3 ray,Pose f)
{
    vec3 q=normalize((p-f.center)/f.radii);
    // Keep the expression on the exposed cap, even when the body has pooled.
    float yaw=-ray.x*(1.-stage.z)*.405;
    q.xz=mat2(cos(yaw),sin(yaw),-sin(yaw),cos(yaw))*q.xz;
    float lift=.171+.143*(1.-stage.z)+.395*(1.-smoothstep(.29,.76,f.height));
    q.yz=mat2(cos(lift),sin(lift),-sin(lift),cos(lift))*q.yz;
    if(q.z<.32) return col;
    vec2 uv=q.xy;
    float tired=1.-smoothstep(.33,.66,f.height);
    float hurt=max(smoothstep(.05,.48,f.hurt),tired*.92);
    float blink=1.-smoothstep(.025,.093,abs(mod(stage.x+1.64*f.team+.38,3.41)-.20));
    float smile=max(f.cheer,stage.z);
    vec2 m=vec2(abs(uv.x),uv.y);
    vec2 e=m-vec2(.347,.009);
    float eyeDot=length(e/vec2(.092,.162-.041*tired-.108*blink))-1.;
    float squeeze=seg(vec2(e.x,abs(e.y)),vec2(-.074,0),vec2(.066,.091));
    float pupil=mix(aa(eyeDot,.093),aa(squeeze-.029,.012),hurt);
    pupil=mix(pupil,aa(abs(e.y-.044+e.x*e.x*6.)-.026,.009)*aa(abs(e.x)-.11,.01),f.cheer);
    vec3 dye=mix(vec3(.16,.016,.086),vec3(.024,.088,.205),f.team);
    col=mix(col,dye*.60,pupil);
    col=mix(col,vec3(1.),aa(length(e-vec2(-sign(uv.x)*.024,.062))-.034,.009)*pupil*(1.-hurt));
    float brow=seg(m,vec2(.223,.213+.084*smile),vec2(.435,.313-.064*smile));
    col=mix(col,dye,aa(brow-.032,.012)*(1.-f.cheer)*(1.-tired*.64));
    float cheek=length((m-vec2(.541,-.132))/vec2(.136,.075));
    col=mix(col,vec3(1.,.364,.412),aa(cheek-1.,.25)*.68);
    vec2 v=uv+vec2(0,.173);
    float grin=aa(abs(v.y+.018-3.7*v.x*v.x)-.024,.01)*aa(abs(v.x)-.113,.009);
    float open=aa(length(v/vec2(.147,.129))-1.,.093)*aa(v.y-.018,.01);
    float mouth=mix(mix(grin,open,smile),aa(length(v/vec2(.088,.093))-1.,.105),hurt);
    col=mix(col,dye*.65,mouth);
    return mix(col,vec3(1.,.436,.473),mouth*aa(length(v+vec2(0,.136))-.079,.012));
}

vec3 syrup(float team)
{
    return mix(vec3(1.,.311,.111),vec3(.006,.668,1.),team);
}

// Rectangular highlights from the overhead panels and the strip lights
// around the ring. They follow the surface normal as the material folds.
float gloss(vec3 rd,vec3 n)
{
    vec3 r=reflect(rd,n);
    float box=aa(abs(r.y-.59)-.055,.049)*aa(abs(r.x+.562)-.19,.112)*smoothstep(.15,.52,r.z);
    float strip=aa(abs(r.x-.889)-.023,.023)*aa(abs(r.y-.13)-.208,.069)*smoothstep(.14,.42,r.z);
    float rim=aa(abs(r.y-.47)-.032,.025)*smoothstep(.25,.83,-r.z);
    float key=sat(dot(r,sun));
    float fill=sat(dot(r,normalize(vec3(.61,.62,-.38))));
    return .61*box+.40*strip+.59*rim+.43*pow(key,23.)+.64*pow(key,126.)+.63*pow(fill,29.);
}
float bubble(vec3 o,vec3 ray,vec3 center,float radius)
{
    vec3 v=center-o;
    float t=dot(ray,v);
    vec3 offset=(v-ray*t)/radius;
    float ring=length(offset);
    float light=aa(abs(ring-.78)-.09,.21)*.32+aa(length(offset-vec3(.26,-.44,.0))-.26,.22);
    return light*smoothstep(.01,.065,t)*(1.-smoothstep(.42,.91,t));
}
vec3 gel(vec3 p,vec3 n,vec3 ray,vec3 rd,vec3 normal,vec3 world,mat3 turn,Pose f,float charge)
{
    float facing=sat(dot(-ray,n));
    float fresnel=pow(1.-facing,3.);
    float light=sat(.48+.52*dot(normal,sun));
    float occ=clamp(.32+.42*clay(p+n*.15,f)/.15+.26*clay(p+n*.34,f)/.34,.44,1.);
    // Estimate optical depth by marching inside the actual deformed volume.
    // Refraction shows the mat markings through thin wrists and the skirt.
    vec3 inside=refract(ray,n,.755);
    float depth=.036;
    for(int i=0;i<12;i++)
    {
        float gap=-clay(p+inside*depth,f);
        if(gap<.002) break;
        depth+=max(.022,gap*.96);
    }
    vec3 through=turn*inside;
    float dist=clamp(-world.y/min(through.y,-.09),0.,4.);
    vec2 uv=world.xz+through.xz*dist;
    vec3 behind=vec3(.82,.871,.985);
    float mat=smoothstep(.08,.31,-through.y)*(1.-smoothstep(stage.y-.47,stage.y,length(uv)));
    if(mat>0.) behind=mix(behind,matColor(uv,length(uv)),mat);
    vec3 base=syrup(f.team);
    vec3 absorb=mix(vec3(.283,2.27,3.48),vec3(3.38,.982,.184),f.team);
    vec3 transmission=exp(-absorb*(depth+.144));
    vec3 lit=behind*transmission;
    vec3 scatter=mix(vec3(.94,.177,.078),vec3(.016,.478,1.),f.team);
    lit+=scatter*(1.-transmission)*(.42+.48*light);
    lit+=base*(.08+.152*light+.18*sat(-normal.y));
    lit*=mix(vec3(.69,.57,.68),vec3(1.09,1.03,1.),light);
    lit*=occ*mix(.66,1.,smoothstep(.0,.18,world.y));
    float haze=pow(sat(dot(normal,normalize(vec3(.19,1.,-.38)))),3.);
    lit+=mix(base,vec3(1.),.41)*(.27*haze+.16*pow(facing,11.));
    lit+=mix(base,vec3(1.),.24)*.41*exp(-sq((world.y-.116)/.067))*occ;
    lit*=1.-.29*pow(1.-facing,1.7);
    // Small trapped air pockets move with the mass, below the glossy skin.
    vec3 q=(p-f.center)/f.radii;
    vec3 dir=normalize(inside/f.radii);
    float foam=bubble(q,dir,vec3(-.54,.391,.446),.043)+bubble(q,dir,vec3(-.64,.296,.412),.021)
        +bubble(q,dir,vec3(.21,.698,.413),.032)+bubble(q,dir,vec3(.59,-.34,.34),.059)
        +bubble(q,dir,vec3(.519,-.428,.374),.024)+bubble(q,dir,vec3(-.34,-.45,.56),.026);
    lit+=foam*.6;
    lit=face(lit,p,ray,f);
    lit+=vec3(.964,.992,1.)*(gloss(rd,normal)*(.42+.58*occ)+.54*fresnel);
    lit+=vec3(1.,.75,.22)*charge*(.041+.82*fresnel);
    return mix(lit,vec3(1.,.95,.8),.59*smoothstep(.79,1.,f.hurt));
}

void fighter(vec3 rd,inout float far,inout vec3 pixel,vec4 loc,vec4 bend,vec4 arms,
    vec4 contact,int team,float charge,float hold)
{
    if(loc.y< -4.) return;
    float s=sin(loc.w), c=cos(loc.w);
    mat3 turn=mat3(vec3(c,0,-s),vec3(0,1,0),vec3(s,0,c));
    bend.xy=(transpose(turn)*vec3(bend.x,0,bend.y)).xz;
    contact.xy=(transpose(turn)*vec3(contact.x,0,contact.y)).xz;
    vec3 pivot=vec3(0,.72,0);
    vec3 axis=loc.xyz+turn*pivot;
    if(hold<0.)
    {
        float tilt=-hold*.97;
        turn=turn*mat3(vec3(1,0,0),vec3(0,cos(tilt),-sin(tilt)),vec3(0,sin(tilt),cos(tilt)));
    }
    vec3 origin=transpose(turn)*(eye.xyz-axis)+pivot;
    vec3 ray=transpose(turn)*rd;
    float w=pow(bend.z,-.355);
    float width=1.48*w+abs(bend.x);
    vec3 low=min(vec3(-width,-.32,-1.12*w-abs(bend.y)),vec3(contact.x-.46*w,-.34,contact.y-.46*w));
    vec3 high=max(vec3(width,max(2.02*bend.z,1.71+max(0.,hold)),1.19*w+abs(bend.y)+abs(arms.x)+.62*arms.z+.43*arms.w),
        vec3(contact.x+.46*w,0,contact.y+.46*w));
    vec3 i0=(low-origin)/ray,i1=(high-origin)/ray;
    vec3 lo=min(i0,i1),hi=max(i0,i1);
    float t=max(0.,max(max(lo.x,lo.y),lo.z)),end=min(far,min(min(hi.x,hi.y),hi.z));
    if(t>=end) return;
    Pose f=pose(float(team),bend,arms,contact,charge,hold);
    float hit=0.;
    vec3 p=vec3(0);
    for(int i=0;i<82;i++)
    {
        p=origin+ray*t;
        hit=clay(p,f);
        if(hit<.0017 || t>end) break;
        t+=hit*.74;
    }
    if(t>end || hit>.0045) return;
    far=t;
    vec2 e=vec2(.0035,-.0035);
    vec3 n=normalize(e.xyy*clay(p+e.xyy,f)+e.yyx*clay(p+e.yyx,f)+
        e.yxy*clay(p+e.yxy,f)+e.xxx*clay(p+e.xxx,f));
    pixel=gel(p,n,ray,rd,turn*n,eye.xyz+rd*t,turn,f,abs(charge));
}

// A thread has a pinched waist and a bead where it will separate. Solve
// against the camera ray directly so sub-pixel strands survive the ray march.
void filament(vec3 rd,inout float far,inout vec3 pixel,vec3 a,vec3 b,float strength,float team,float sag,float extent)
{
    vec3 v=b-a, rel=a-eye.xyz;
    float len=length(v);
    if(len<.12 || strength<.015) return;
    vec3 screenAxis=v-rd*dot(rd,v);
    float u=sat(-dot(rel,screenAxis)/max(.00001,dot(screenAxis,screenAxis)));
    // Project onto the sagging curve, then clamp to the two remaining ends
    // when the middle has snapped. Gravity acts in world space.
    vec3 drop=vec3(0,4.*sag,0);
    vec3 tangent=v-drop*(1.-2.*u);
    tangent-=rd*dot(tangent,rd);
    u=sat(u-dot(rel+v*u-drop*u*(1.-u),tangent)/max(.00001,dot(tangent,tangent)));
    u=u<.5?min(.5*extent,u):max(1.-.5*extent,u);
    float neck=pow(abs(2.*u-1.),3.);
    float radius=(.049+.135*neck+.023*exp(-sq((u-.63)/.067)))*sqrt(strength)/(1.+.11*len);
    vec3 center=rel+v*u-drop*u*(1.-u);
    float d=dot(rd,center);
    vec3 radial=rd*d-center;
    float gap=length(radial)-radius;
    float z=sqrt(max(0.,radius*radius-dot(radial,radial)));
    d-=z;
    if(gap>.006 || d>=far || d<=0.) return;
    vec3 normal=normalize(radial-z*rd);
    vec3 shine=syrup(team)*(.83+.25*normal.y)+.14;
    shine+=.59*gloss(rd,normal)+.34*sq(1.-sat(dot(normal,-rd)));
    pixel=mix(pixel,shine,aa(gap,.005)*.94);
    far=d;
}
void peel(vec3 rd,inout float far,inout vec3 pixel,vec4 loc,vec4 contact,float team)
{
    if(loc.y<.018 || contact.z<=0.) return;
    vec2 back=-vec2(sin(loc.w),cos(loc.w));
    vec3 a=loc.xyz+vec3(.32*contact.x,.214,.32*contact.y);
    vec3 b=vec3(loc.x+contact.x,.012,loc.z+contact.y);
    a.xz+=back*.24;
    b.xz+=back*.54;
    if(length(b.xz)>stage.y) return;
    filament(rd,far,pixel,a,mix(a,b,smoothstep(.0,.77,contact.z)),contact.z,team,0.,1.);
    b.xz-=vec2(-back.y,back.x)*.26;
    filament(rd,far,pixel,a,mix(a,b,smoothstep(.26,.91,contact.z)),.48*contact.z,team,0.,1.);
}
vec3 stickyHand(vec4 loc,vec4 bend,vec4 arms,vec4 contact,float team,float wind,float hold)
{
    float s=sin(loc.w), c=cos(loc.w);
    mat3 turn=mat3(vec3(c,0,-s),vec3(0,1,0),vec3(s,0,c));
    bend.xy=(transpose(turn)*vec3(bend.x,0,bend.y)).xz;
    contact.xy=(transpose(turn)*vec3(contact.x,0,contact.y)).xz;
    Pose f=pose(team,bend,arms,contact,wind,hold);
    float side=abs(arms.x)>.01?arms.x:-s;
    return loc.xyz+turn*(side<0.?f.left.hand:f.right.hand);
}
void sticky(vec3 rd,inout float far,inout vec3 pixel)
{
    peel(rd,far,pixel,r0,r3,0.);
    peel(rd,far,pixel,u0,u3,1.);
    if(abs(stage.w)<.012) return;
    float team=stage.w>0.?0.:1.;
    vec3 a=team==0.?stickyHand(r0,r1,r2,r3,0.,power.x,power.z):stickyHand(u0,u1,u2,u3,1.,power.y,power.w);
    vec4 bend=team==0.?u1:r1;
    vec3 b=(team==0.?u0:r0).xyz+vec3(bend.x*.63,bend.z*.87,bend.y*.63+.31);
    // Once the neck breaks, both loose ends retreat towards the skin.
    float strength=abs(stage.w);
    float link=smoothstep(.0,.24,strength);
    float sag=min(.31*(1.-strength),.65*min(a.y,b.y));
    filament(rd,far,pixel,a,b,strength,team,max(.0,sag),link);
}
