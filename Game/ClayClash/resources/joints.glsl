// Same 30-bit fields and joint order as StageView.Pose. The vertex
// attributes are flat, so decoding neither interpolates nor rounds bits.
uint bits(float value) { return floatBitsToUint(value)-0x20000000u; }
vec3 unpackPoint(float value)
{
    uint v=bits(value);
    return vec3(uvec3(v,v>>10,v>>20)&1023u)/1023.;
}
vec3 originOf(float value) { return unpackPoint(value)*16.-8.; }
vec3 relative(float value) { return unpackPoint(value)*5.6-vec3(2.8,1.68,2.8); }
uint mode() { return bits(eye.w)&3u; }

struct Arm
{
    vec3 shoulder;
    vec3 elbow;
    vec3 hand;
    vec3 wrist;
    vec3 thumb;
    vec2 radius;
    float fist;
};
struct Leg
{
    vec3 hip;
    vec3 knee;
    vec3 heel;
    vec3 toe;
    vec3 hem;
    vec2 radius;
};
struct Pose
{
    mat3 turn;
    vec3 offset;
    vec3 center;
    vec3 radii;
    mat3 headFrame;
    vec3 shoulders;
    vec3 pelvis;
    Arm left;
    Arm right;
    Leg leftLeg;
    Leg rightLeg;
    float height;
    float waist;
    float team;
    float hurt;
    float cheer;
    float charge;
};

// Approximate volume conservation. Each half of a limb can be squeezed
// or elongated independently, even when the hand or sole stays planted.
float girth(vec3 a,vec3 b,float rest)
{
    return clamp(sqrt(rest/max(.001,length(a-b))),.58,1.23);
}
Arm arm(float side,vec3 shoulder,vec3 elbow,vec3 hand)
{
    vec2 scale=vec2(girth(shoulder,elbow,.437),girth(elbow,hand,.486));
    float fist=.201*mix(1.,scale.y,.46);
    vec3 d=hand-elbow;
    vec3 wrist=hand-d*min(.71,fist*.94/max(.001,length(d)));
    vec3 thumb=hand+vec3(-side*.141,.044,.062)*fist/.2;
    return Arm(shoulder,elbow,hand,wrist,thumb,vec2(.145,.128)*scale,fist);
}
Leg leg(float side,vec3 hip,vec3 knee,vec3 toe)
{
    vec3 heel=toe-vec3(side*.043,-.006,.143);
    vec2 scale=vec2(girth(hip,knee,.381),girth(knee,heel,.437));
    return Leg(hip,knee,heel,toe,mix(hip,knee,.31),vec2(.158,.129)*scale);
}

Pose pose(float team,vec4 a,vec4 b,vec4 c,vec4 d,float angles,float shape)
{
    Pose f;
    vec3 rotation=unpackPoint(angles);
    float spin=(rotation.x-.5)*TAU;
    float s=sin(spin), co=cos(spin);
    float angle=rotation.y*1.21;
    f.turn=mat3(vec3(co,0,-s),vec3(0,1,0),vec3(s,0,co))
        *mat3(vec3(1,0,0),vec3(0,cos(angle),-sin(angle)),vec3(0,sin(angle),cos(angle)));
    mat3 inv=transpose(f.turn);
    f.offset=originOf(a.x);
    f.center=inv*relative(a.y);
    f.shoulders=inv*relative(a.z);
    f.pelvis=inv*relative(a.w);
    f.left=arm(-1.,inv*relative(b.x),inv*relative(b.y),inv*relative(b.z));
    f.right=arm(1.,inv*relative(b.w),inv*relative(c.x),inv*relative(c.y));
    f.leftLeg=leg(-1.,inv*relative(c.z),inv*relative(c.w),inv*relative(d.x));
    f.rightLeg=leg(1.,inv*relative(d.y),inv*relative(d.z),inv*relative(d.w));

    vec3 state=unpackPoint(shape);
    f.height=state.x+.3;
    f.hurt=state.y;
    f.charge=state.z;
    f.team=team;
    f.cheer=float(mode())==team+1.?1.:0.;
    float rise=smoothstep(.31,.80,f.height), low=1.-rise;
    float slump=1.-smoothstep(.31,.56,f.height);
    f.waist=girth(f.shoulders,f.pelvis,.598);
    vec3 neck=f.center-f.shoulders;
    float elongate=clamp((length(neck)-.62)*.56,-.17,.26)-.105*f.hurt;
    f.radii=vec3(.502+.072*low,.34+.155*rise,.448+.041*low)
        *vec3(1.-.46*elongate,1.+elongate,1.-.46*elongate);
    vec3 view=normalize(inv*(eye.xyz-f.offset));
    float playing=mode()==3u?0.:1.;
    float tilt=.29*(rotation.z*2.-1.)+.395*neck.x;
    float yaw=.321*view.x*playing;
    float pitch=.073+.126*playing+.259*slump;
    mat3 roll=mat3(vec3(cos(tilt),-sin(tilt),0),vec3(sin(tilt),cos(tilt),0),vec3(0,0,1));
    mat3 look=mat3(vec3(cos(yaw),0,sin(yaw)),vec3(0,1,0),vec3(-sin(yaw),0,cos(yaw)));
    mat3 nod=mat3(vec3(1,0,0),vec3(0,cos(pitch),sin(pitch)),vec3(0,-sin(pitch),cos(pitch)));
    f.headFrame=nod*look*roll;
    return f;
}

vec3 onStage(Pose f,vec3 p) { return f.offset+f.turn*p; }
Pose red,blue;

vec3 attachment(uint id)
{
    bool first=id<15u;
    uint i=id%15u+1u;
    vec4 row=i<4u?(first?r0:u0):i<8u?(first?r1:u1):i<12u?(first?r2:u2):(first?r3:u3);
    return (first?red.offset:blue.offset)+relative(row[i%4u]);
}
