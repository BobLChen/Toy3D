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

// A loaded segment necks down in the middle. Keep its joint ends round
// and let the stretched material bow slightly between the two masses.
float rubber(vec3 p,vec3 a,vec3 b,float r)
{
    vec3 d=b-a;
    float d2=dot(d,d);
    float u=sat(dot(p-a,d)/max(.0001,d2));
    float bend=4.*u*(1.-u)*smoothstep(.19,.93,d2);
    vec3 local=p-(a+d*u);
    local.y+=.058*bend;
    return length(local)-r*(1.04-.31*bend);
}

float armSkin(vec3 p,Arm a)
{
    float d=rubber(p,a.shoulder,a.elbow,a.radius.x);
    d=fuse(d,rubber(p,a.elbow,a.wrist,a.radius.y),.056);
    float pressed=1.-smoothstep(.15,.33,a.hand.y);
    vec3 palm=mix(vec3(.94,1.07,1.),vec3(1.12,.76,1.18),pressed);
    d=fuse(d,egg(p-a.hand,palm*a.fist),.074);
    d=fuse(d,length(p-a.thumb)-a.fist*.454,.039);
    return d;
}
float legSkin(vec3 p,Leg leg)
{
    float d=rubber(p,leg.hip,leg.knee,leg.radius.x);
    d=fuse(d,rubber(p,leg.knee,leg.heel,leg.radius.y),.062);
    d=fuse(d,egg(p-leg.toe,vec3(.194,.134,.275)*mix(vec3(1.),vec3(1.16,.8,1.15),smoothstep(.14,.156,leg.radius.y))),.067);
    return d;
}
float shorts(vec3 p,Pose f)
{
    float d=egg(p-f.pelvis,vec3(.347,.209,.269));
    d=fuse(d,capsule(p,f.leftLeg.hip,f.leftLeg.hem,.186),.052);
    return fuse(d,capsule(p,f.rightLeg.hip,f.rightLeg.hem,.186),.052);
}
float clay(vec3 p,Pose f)
{
    vec3 hp=f.headFrame*(p-f.center);
    float head=egg(hp,f.radii);
    float band=abs(hp.y/f.radii.y-.504)-.126;
    head=min(head,max(head-.014,band*f.radii.y));
    vec3 ear=vec3(abs(hp.x)-f.radii.x+.012,hp.y+.041,hp.z);
    head=fuse(head,egg(ear,vec3(.092,.125,.095)),.036);
    head=fuse(head,egg(hp-vec3(0,-.057,f.radii.z-.012),vec3(.066,.059,.067)),.033);

    vec3 waist=mix(f.pelvis,f.shoulders,.41);
    float body=capsule(p,f.pelvis,waist,.235*f.waist);
    body=fuse(body,capsule(p,waist,f.shoulders,.253*f.waist),.059);
    body=fuse(body,egg(p-f.shoulders+vec3(0,.055,0),vec3(.381,.231,.261)),.07);
    body=fuse(body,capsule(p,f.left.shoulder,f.shoulders,.145),.066);
    body=fuse(body,capsule(p,f.right.shoulder,f.shoulders,.145),.066);
    body=fuse(body,capsule(p,f.shoulders,f.center,.153*girth(f.shoulders,f.center,.586)),.081);
    body=fuse(body,head,.066);
    body=fuse(body,armSkin(p,f.left),.079);
    body=fuse(body,armSkin(p,f.right),.079);
    body=fuse(body,legSkin(p,f.leftLeg),.061);
    body=fuse(body,legSkin(p,f.rightLeg),.061);
    return min(body,shorts(p,f));
}

vec3 face(vec3 col,vec3 p,Pose f)
{
    vec3 q=f.headFrame*(p-f.center)/f.radii;
    if(q.z<.32 || length(q)>1.15) return col;
    vec2 uv=q.xy-vec2(0,.025);
    float tired=1.-smoothstep(.33,.66,f.height);
    float hurt=max(smoothstep(.05,.48,f.hurt),tired*.92);
    float blink=1.-smoothstep(.025,.093,abs(mod(stage.x+1.64*f.team+.38,3.41)-.20));
    float smile=max(f.cheer,mode()==3u?1.:0.);
    vec2 m=vec2(abs(uv.x),uv.y);
    vec2 e=m-vec2(.365,.009);
    float eyeDot=length(e/vec2(.098,.174-.034*tired-.119*blink))-1.;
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
    vec2 v=uv+vec2(0,.273);
    float grin=aa(abs(v.y+.018-3.7*v.x*v.x)-.024,.01)*aa(abs(v.x)-.113,.009);
    float open=aa(length(v/vec2(.16,.145))-1.,.093)*aa(v.y-.018,.01);
    float mouth=mix(mix(grin,open,smile),aa(length(v/vec2(.088,.093))-1.,.105),hurt);
    col=mix(col,dye*.65,mouth);
    return mix(col,vec3(1.,.436,.473),mouth*aa(length(v+vec2(0,.136))-.079,.012));
}

float wrapDistance(vec3 p,Arm arm)
{
    vec3 local=p-arm.wrist;
    vec3 axis=arm.hand-arm.elbow;
    axis/=max(.001,length(axis));
    return max(abs(dot(local,axis)+.052)-.041,length(local)-.161);
}
vec3 sportswear(vec3 p,Pose f,vec3 lit,float light,float occ)
{
    vec3 fabric=mix(vec3(.586,.041,.113),vec3(.045,.216,.547),f.team);
    vec3 trim=mix(cream,lemon,f.team);
    vec3 paint=fabric;
    vec3 h=f.headFrame*(p-f.center)/f.radii;
    float band=abs(h.y-.504);
    if(length(h)<1.078 && band<.139)
    {
        paint=mix(trim,fabric,aa(band-.026,.01));
        // A simple team disc on the elastic sweatband.
        vec2 badge=h.xy-vec2(0,.5);
        if(h.z>.59)
        {
            paint=mix(paint,trim,aa(length(badge)-.113,.01));
            paint=mix(paint,fabric,aa(length(badge)-.076,.01));
        }
    }
    else if(min(wrapDistance(p,f.left),wrapDistance(p,f.right))<.002) paint=trim;
    else if(shorts(p,f)<.008)
    {
        vec3 q=p-f.pelvis;
        paint=mix(fabric,fabric*1.24,smoothstep(-.21,.041,q.y));
        paint=mix(paint,trim,aa(abs(q.y-.124)-.044,.009));
        paint=mix(paint,trim,.94*aa(abs(q.z)-.035,.009)*smoothstep(.22,.32,abs(q.x)));
        if(q.z>.195)
        {
            paint=mix(paint,ink,aa(length(q.xy-vec2(0,.045))-.070,.009));
            paint=mix(paint,lemon,aa(length(q.xy-vec2(0,.045))-.041,.009));
        }
    }
    else return lit;
    return paint*mix(vec3(.64,.54,.72),vec3(1.1,1.05,1.),light)*(.5+.5*occ);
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
    vec3 q=f.headFrame*(p-f.center)/f.radii;
    vec3 dir=normalize(f.headFrame*inside/f.radii);
    float foam=bubble(q,dir,vec3(-.54,.391,.446),.043)+bubble(q,dir,vec3(-.64,.296,.412),.021)
        +bubble(q,dir,vec3(.21,.698,.413),.032)+bubble(q,dir,vec3(.59,-.34,.34),.059)
        +bubble(q,dir,vec3(.519,-.428,.374),.024)+bubble(q,dir,vec3(-.34,-.45,.56),.026);
    lit+=foam*.6;
    lit=face(lit,p,f);
    lit+=vec3(.964,.992,1.)*(gloss(rd,normal)*(.42+.58*occ)+.54*fresnel);
    lit=sportswear(p,f,lit,light,occ);
    lit+=vec3(1.,.75,.22)*charge*(.041+.82*fresnel);
    return mix(lit,vec3(1.,.95,.8),.59*smoothstep(.79,1.,f.hurt));
}

void fighter(vec3 rd,inout float far,inout vec3 pixel,Pose f,float charge)
{
    if(f.offset.y< -4.) return;
    vec3 origin=transpose(f.turn)*(eye.xyz-f.offset);
    vec3 ray=transpose(f.turn)*rd;
    // Bound the extremes of each articulated limb, including the trailing foot.
    vec3 low=f.center-f.radii-.19, high=f.center+f.radii+.19;
    vec3 a=min(min(f.left.hand,f.right.hand),min(f.left.elbow,f.right.elbow));
    vec3 b=max(max(f.left.hand,f.right.hand),max(f.left.elbow,f.right.elbow));
    a=min(a,min(f.left.shoulder,f.right.shoulder));
    b=max(b,max(f.left.shoulder,f.right.shoulder));
    a=min(a,min(min(f.leftLeg.toe,f.rightLeg.toe),min(f.leftLeg.knee,f.rightLeg.knee)));
    b=max(b,max(max(f.leftLeg.toe,f.rightLeg.toe),max(f.leftLeg.knee,f.rightLeg.knee)));
    low=min(low,min(a-.35,min(f.pelvis,f.shoulders)-.48));
    high=max(high,max(b+.35,max(f.pelvis,f.shoulders)+.48));
    vec3 i0=(low-origin)/ray,i1=(high-origin)/ray;
    vec3 lo=min(i0,i1),hi=max(i0,i1);
    float t=max(0.,max(max(lo.x,lo.y),lo.z)),end=min(far,min(min(hi.x,hi.y),hi.z));
    if(t>=end) return;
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
    pixel=gel(p,n,ray,rd,f.turn*n,eye.xyz+rd*t,f.turn,f,abs(charge));
}

// A thread has a pinched waist and a bead where it will separate. Solve
// against the camera ray directly so sub-pixel strands survive the ray march.
void filament(vec3 rd,inout float far,inout vec3 pixel,vec3 a,vec3 b,float strength,vec2 teams,vec2 roots,float sag,float extent)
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
    float edge=mix(roots.x,roots.y,u);
    float radius=(mix(.082,edge,neck)+.014*exp(-sq((u-.63)/.067)))*sqrt(strength)/(1.+.27*len);
    vec3 center=rel+v*u-drop*u*(1.-u);
    float d=dot(rd,center);
    vec3 radial=rd*d-center;
    float gap=length(radial)-radius;
    float z=sqrt(max(0.,radius*radius-dot(radial,radial)));
    d-=z;
    if(gap>.006 || d>=far || d<=0.) return;
    vec3 normal=normalize(radial-z*rd);
    float team=mix(teams.x,teams.y,smoothstep(.39,.61,u));
    vec3 shine=syrup(team)*(.82+.26*normal.y)+.096;
    shine+=.59*gloss(rd,normal)+.34*sq(1.-sat(dot(normal,-rd)));
    pixel=mix(pixel,shine,aa(gap,.005)*.94);
    far=d;
}
void peel(vec3 rd,inout float far,inout vec3 pixel,uint code,uint team)
{
    float strength=float((code>>11)&7u)/7.;
    if(strength<.01) return;
    vec3 point=attachment((code&15u)+team*15u);
    float angle=(float((code>>4)&15u)/15.-.5)*TAU;
    vec2 delta=vec2(cos(angle),sin(angle))*(1.8*float((code>>8)&7u)/7.);
    vec3 pad=vec3(point.x+delta.x,.012,point.z+delta.y);
    filament(rd,far,pixel,point,pad,strength,vec2(team),vec2(.119,.135),.02,smoothstep(.0,.47,strength));
}

float patchRadius(uint id)
{
    const float radii[15]=float[15](.46,.29,.25,.16,.14,.2,.16,.14,.2,.16,.16,.18,.16,.16,.18);
    return radii[id%15u];
}

void sticky(vec3 rd,inout float far,inout vec3 pixel)
{
    peel(rd,far,pixel,bits(eye.w)>>2,0u);
    peel(rd,far,pixel,bits(eye.w)>>16,1u);
    for(uint i=0u;i<4u;i++)
    {
        uint link=bits(i<2u?stage.z:stage.w)>>((i&1u)*15u);
        float strength=float((link>>10)&31u)/31.;
        if(strength<.01) continue;
        uint from=link&31u, to=(link>>5)&31u;
        vec3 a=attachment(from), b=attachment(to);
        vec2 roots=vec2(patchRadius(from),patchRadius(to));
        vec3 v=b-a;
        float len=length(v);
        if(len<.92*(roots.x+roots.y)) continue;
        // Anchor just under each skin so the shoulders of the strand
        // widen into that particular hand, cheek, knee or torso.
        a+=v*(.68*roots.x/len);
        b-=v*(.68*roots.y/len);
        float sag=min(.17*length(a-b)*(1.41-strength),.57*min(a.y,b.y));
        filament(rd,far,pixel,a,b,strength,vec2(from/15u,to/15u),roots*.77,max(.0,sag),smoothstep(.0,.21,strength));
    }
}
