// A continuous clay surface joins the head, tummy, legs and ears. Fists,
// wrist wraps and soles keep a sharper seam. Coordinates are in ring metres.
struct Pose
{
    vec4 bend;
    vec4 arms;
    vec4 stepper;
    float team;
    float tension;
    float grip;
    float cheer;
    float bob;
};
float egg(vec3 p,vec3 r) {return (length(p/r)-1.)*min(min(r.x,r.y),r.z);}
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
vec2 nearer(vec2 a,float d,float m) {return a.x<d?a:vec2(d,m);}
vec3 knead(vec3 p,Pose f)
{
    p.y/=f.bend.z;
    // A damped compression wave travels from the impact towards the ears.
    float ripple=f.stepper.w*(1.-f.stepper.w)*.34*sin(7.*p.y+18.*f.stepper.w);
    p.xz*=sqrt(f.bend.z)*(1.-ripple);
    p.xz-=f.bend.xy*smoothstep(.15,2.14,p.y);
    p.z-=f.stepper.y*.25*p.y;
    return p;
}
vec2 clay(vec3 q,Pose f)
{
    vec3 p=knead(q,f);
    float side=p.x<0.?-1.:1.;
    float stride=side*f.stepper.x;
    float flex=side*f.bend.w;
    vec3 u=vec3(abs(p.x),p.y,p.z);
    float head=egg(p-vec3(0,1.54,.025),vec3(.678,.626,.601));
    float tummy=egg(p-vec3(0,.822,0),vec3(.531,.63,.463));
    float lump=fuse(head,tummy,.20);
    vec3 foot=vec3(.297,.201+.164*max(0.,stride),.052+stride*.284);
    lump=fuse(lump,capsule(u,vec3(.23,.58,0),foot,.204),.113);

    vec3 tip=vec3(.457+.14*flex,2.303+.064*flex,-.008);
    if(f.team>.5) tip=vec3(.46+.21*flex,2.461+.102*flex,-.177+.155*f.bob);
    vec3 root=vec3(.356,1.946,-.028);
    vec3 axis=tip-root;
    float h=sat(dot(u-root,axis)/dot(axis,axis));
    float ear=length(u-root-axis*h)-mix(.197,.087+.059*f.team,h);
    lump=fuse(lump,ear,.056);
    vec2 d=vec2(lump,1.);
    d=nearer(d,capsule(u,root+vec3(.015,.129,.15),tip+vec3(0,-.031,.069+.062*f.team),.060),8.);
    d=nearer(d,egg(u-foot,vec3(.276,.215,.341)),2.);

    float attack=side>0.?f.arms.y:f.arms.x;
    float block=f.arms.z;
    float raised=max(0.,f.grip);
    float wind=side==f.stepper.z?f.tension:0.;
    float extend=f.arms.w;
    float jab=sat(attack*1.35);
    vec3 shoulder=vec3(.424,1.053,.035);
    vec3 palm=vec3(.635-.306*block-.292*jab-.274*extend+.11*wind,
        .977+.532*block+.35*jab+.19*extend+1.04*raised-.14*wind+.729*f.cheer+.066*f.bob,
        .414+.263*block+attack*.82+.42*extend-.75*wind-.189*stride-.12*f.cheer);
    vec3 axisArm=normalize(palm-shoulder);
    vec3 wrist=palm-axisArm*.207;
    float arm=capsule(u,shoulder,wrist,.163);
    d=nearer(d,arm,1.);
    d=nearer(d,capsule(u,wrist-axisArm*.107,wrist,.213),3.);
    float glove=egg(u-palm,vec3(.31,.336,.33)+wind*.082+jab*.026);
    float thumb=length(u-palm-vec3(-.174,-.123,.114))-.146;
    d=nearer(d,fuse(glove,thumb,.072),4.);
    // Slightly raised woven band around the brow.
    float band=max(head-.025,abs(p.y-1.873-.045*p.x)-.078);
    d=nearer(d,band,5.);
    d=nearer(d,length(p-vec3(0,1.868,.555))-.099,6.);
    d.x*=min(f.bend.z,inversesqrt(f.bend.z));
    return d;
}

vec3 paint(vec3 q,float material,Pose f)
{
    vec3 p=knead(q,f);
    vec3 c=mix(coral,aqua,f.team);
    vec3 dark=mix(vec3(.84,.083,.173),vec3(.125,.343,.86),f.team);
    vec3 band=mix(cream,lemon,f.team);
    vec3 blush=mix(vec3(1.,.597,.426),vec3(.176,.968,1.),f.team);
    float w=.009;
    if(material==8.) return mix(vec3(.62,.074,.202),vec3(.08,.326,.737),f.team);
    if(material==6.) return mix(ink,lemon,aa(length(p.xy-vec2(0,1.866))-.045,w));
    if(material==5.) return mix(band,dark,aa(abs(p.y-1.865-p.x*.045)-.015,.006));
    if(material==4.) return mix(dark,lemon,.57*f.tension);
    if(material==3.) return band;
    if(material==2.) return mix(dark,ink,.21+aa(p.y-.088,.008)*.45);
    c=mix(c,blush,.19+.095*p.y);
    if(p.z<.15) return c;
    // Belly patch and a little navel.
    vec2 tummy=p.xy-vec2(0,.735);
    c=mix(c,mix(cream,blush,.27),aa(length(tummy/vec2(.352,.368))-1.,.035)*smoothstep(.23,.38,p.z));
    c=mix(c,mix(c,dark,.42),aa(length(tummy+vec2(0,.116))-.029,w));
    if(p.y<1.06 || p.y>1.845 || p.z<.29) return c;
    vec2 uv=p.xy-vec2(0,1.50);
    vec2 mir=vec2(abs(uv.x),uv.y);
    float hurt=smoothstep(.12,.58,f.stepper.w);
    float blink=1.-smoothstep(.018,.082,abs(mod(stage.x+1.64*f.team+.38,3.41)-.20));
    float smile=max(f.cheer,stage.z);
    vec2 e=mir-vec2(.228,.018);
    float dotEye=length(e/vec2(.058,.114-.102*blink))-1.;
    float cross=min(seg(e,vec2(-.055,.06),vec2(.055,-.06)),seg(e,vec2(.055,.06),vec2(-.055,-.06)));
    float mask=mix(aa(dotEye,.12),aa(cross-.022,.008),hurt);
    mask=mix(mask,aa(abs(e.y-.031+e.x*e.x*9.)-.019,w)*aa(abs(e.x)-.078,w),f.cheer);
    c=mix(c,ink,mask);
    c=mix(c,vec3(1.),aa(length(e-vec2(-.012,.049))-.018,.006)*mask);
    float brow=seg(mir,vec2(.15,.167+.04*smile),vec2(.303,.226-.025*smile));
    c=mix(c,ink,aa(brow-.025,w)*(1.-f.cheer));
    float cheeks=length((mir-vec2(.371,-.081))/vec2(.102,.055));
    c=mix(c,vec3(1.,.261,.369),aa(cheeks-1.,.13)*.72);
    vec2 m=uv+vec2(0,.117);
    float grin=abs(m.y+.022-3.7*m.x*m.x)-.019;
    float mouth=aa(grin,w)*aa(abs(m.x)-.110,w);
    mouth=mix(mouth,aa(length(m/vec2(.067,.087))-1.,.093),hurt);
    mouth=mix(mouth,aa(length(m/vec2(.118,.089))-1.,.093)*aa(m.y-.006,w),smile);
    c=mix(c,ink,mouth);
    c=mix(c,vec3(1.,.382,.439),mouth*aa(length(m+vec2(0,.118))-.067,w));
    return c;
}

void fighter(vec3 rd,inout float far,inout vec3 pixel,vec4 loc,vec4 bend,vec4 arms,
    vec4 foot,int team,float charge,float hold)
{
    if(loc.y< -4.) return;
    float s=sin(loc.w), c=cos(loc.w);
    mat3 turn=mat3(vec3(c,0,-s),vec3(0,1,0),vec3(s,0,c));
    vec3 origin=transpose(turn)*(eye.xyz-loc.xyz);
    vec3 ray=transpose(turn)*rd;
    bend.xy=(transpose(turn)*vec3(bend.x,0,bend.y)).xz;
    if(hold<0.)
    {
        float tilt=-hold*1.15;
        mat2 rot=mat2(cos(tilt),sin(tilt),-sin(tilt),cos(tilt));
        origin.yz=rot*(origin.yz-vec2(1.,0))+vec2(1.,0);
        ray.yz=rot*ray.yz;
    }
    Pose f=Pose(bend,arms,foot,float(team),charge,hold,eye.w==float(team+1)?1.:0.,sin(stage.x*5.+float(team)));
    float reach=max(arms.x,arms.y);
    float width=1.23*inversesqrt(bend.z)+abs(bend.x);
    vec3 low=vec3(-width,-.12,-1.12-abs(bend.y));
    vec3 high=vec3(width,2.82*bend.z,1.24+abs(bend.y)+reach+.64*arms.w+foot.y*.6);
    vec3 i0=(low-origin)/ray,i1=(high-origin)/ray;
    vec3 lo=min(i0,i1),hi=max(i0,i1);
    float t=max(0.,max(max(lo.x,lo.y),lo.z)),end=min(far,min(min(hi.x,hi.y),hi.z));
    if(t>=end) return;
    vec2 hit=vec2(0);
    vec3 p=vec3(0);
    for(int i=0;i<64;i++)
    {
        p=origin+ray*t;
        hit=clay(p,f);
        if(hit.x<.0018 || t>end) break;
        t+=hit.x*.79;
    }
    if(t>end || hit.x>.0045) return;
    far=t;
    vec2 e=vec2(.0035,-.0035);
    vec3 n=normalize(e.xyy*clay(p+e.xyy,f).x+e.yyx*clay(p+e.yyx,f).x+
        e.yxy*clay(p+e.yxy,f).x+e.xxx*clay(p+e.xxx,f).x);
    float occ=clamp(.45+.35*clay(p+n*.15,f).x/.15+.2*clay(p+n*.38,f).x/.38,.48,1.);
    vec3 normal=turn*n;
    vec3 col=paint(p,hit.y,f);
    float diff=dot(normal,sun);
    float spec=max(0.,dot(normal,normalize(sun-rd)));
    float radius=1.-sat(dot(n,-ray));
    float fresnel=sq(radius);
    vec3 lit=col*mix(vec3(.55,.43,.64),vec3(1.12,1.036,.988),sat(.48+.58*diff));
    lit+=vec3(.21,.09,.03)*max(0.,-normal.y)*(.44+.56*col);
    lit=lit*occ*mix(.52,1.,smoothstep(.01,.33,p.y+loc.y));
    lit+=vec3(.16,.28,.36)*fresnel+vec3(.51,.38,.19)*pow(max(dot(normal,normalize(vec3(.7,.5,-1.))),0.),4.);
    lit+=vec3(1.,.97,.91)*(.155*pow(spec,9.)+.38*pow(spec,64.))*occ;
    lit+=vec3(1.,.72,.14)*charge*(.024+.79*fresnel);
    pixel=mix(lit,vec3(1.,.99,.85),.91*smoothstep(.765,1.,foot.w));
}
