// Local +Z points at the opponent. The gel stretches along the segments
// between the joints. Neither the face nor the feet share a body-wide scale.
struct Arm
{
    vec3 shoulder;
    vec3 elbow;
    vec3 hand;
    vec3 wrist;
    vec3 thumb;
    float radius;
    float fist;
};
struct Leg
{
    vec3 hip;
    vec3 knee;
    vec3 heel;
    vec3 toe;
    vec3 hem;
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
    float rise;
    float team;
    float hurt;
    float cheer;
};

Arm arm(Pose f,float side,vec4 arms,float wind,float grip)
{
    float punch=max(0.,arms.x*side);
    float pull=max(0.,wind*side);
    float guard=arms.y, reach=arms.z, hoist=max(0.,grip);
    float jab=sat(punch*2.6);
    float t=stage.x*4.4+side*1.63+f.team;
    float front=side==mix(1.,-1.,f.team)?1.:0.;
    float low=1.-f.rise;
    float relaxed=1.-max(max(guard,reach),max(pull,jab));
    vec3 shoulder=f.shoulders+vec3(.345*side,.012-.055*front,.0);
    vec3 hand=shoulder+vec3(side*(.363+.066*low+.046*sin(t)),
        -.387+.243*front+.083*cos(t)-.22*low,.369+.147*front-.168*arms.w*side);
    // A guard brings the hands up to the cheeks. A grab reaches with both
    // palms and lifts from below the weight of the other player.
    hand=mix(hand,f.shoulders+vec3(.34*side,.384,.55),guard);
    hand=mix(hand,f.shoulders+vec3(.342*side,-.149+1.31*hoist,.906-.19*hoist),reach);
    hand=mix(hand,shoulder+vec3(.396*side,-.217,-.385),pull);
    hand=mix(hand,f.shoulders+vec3(.205*side,-.083,.538+.82*punch),jab);
    hand=mix(hand,f.shoulders+vec3(.768*side,.781+.139*sin(t),.146),f.cheer);
    hand.x+=side*.235*low*relaxed;
    hand.y=max(.157,hand.y);
    vec3 elbow=mix(shoulder,hand,.49);
    elbow.y-=.235*(1.-jab)+guard*.154;
    elbow.z-=.217*(1.-jab);
    elbow.x+=side*(.132+.155*guard-.104*jab);
    elbow.y=max(.146,elbow.y);
    float fist=.195+.029*jab+.045*pull+.012*guard;
    vec3 wrist=hand-normalize(hand-elbow)*min(fist*.94,length(hand-elbow)*.71);
    vec3 thumb=hand+vec3(-side*.141,.044,.062);
    return Arm(shoulder,elbow,hand,wrist,thumb,.135-.024*jab,fist);
}

Leg leg(Pose f,float side,vec4 contact,float stride,float grip)
{
    float low=1.-f.rise;
    float stepper=side*stride;
    float lead=side*mix(1.,-1.,f.team);
    // One sole rolls up as the other stretches back against the mat.
    float lift=max(0.,stepper);
    vec2 drag=contact.xy*(.51-.31*lift+.174*lead);
    vec3 hip=f.pelvis+vec3(.167*side,-.022,0);
    vec3 heel=vec3(side*(.338+.209*low),.113+.157*lift,.127*lead-.116-.57*low);
    heel.xz+=drag;
    heel.z+=.177*stepper+.26*max(0.,-grip)*lead;
    vec3 knee=mix(hip,heel,.48)+vec3(side*(.076+.19*low),.003,.147+.12*low+.112*lift);
    knee.y=max(.166,knee.y);
    vec3 toe=heel+vec3(side*.043,-.006,.143+.038*low);
    return Leg(hip,knee,heel,toe,mix(hip,knee,.31));
}

Pose pose(float team,vec4 loc,vec4 bend,vec4 arms,vec4 contact,float wind,float grip)
{
    Pose f;
    float s=sin(loc.w), c=cos(loc.w);
    f.turn=mat3(vec3(c,0,-s),vec3(0,1,0),vec3(s,0,c));
    bend.xy=(transpose(f.turn)*vec3(bend.x,0,bend.y)).xz;
    contact.xy=(transpose(f.turn)*vec3(contact.x,0,contact.y)).xz;
    // During a throw, rotate around the abdomen instead of the soles.
    vec3 pivot=vec3(0,1.12,0);
    f.offset=loc.xyz;
    if(grip<0.)
    {
        float angle=-grip*1.21;
        f.turn=f.turn*mat3(vec3(1,0,0),vec3(0,cos(angle),-sin(angle)),vec3(0,sin(angle),cos(angle)));
        f.offset+=pivot-f.turn*pivot;
    }
    vec3 view=normalize(transpose(f.turn)*(eye.xyz-f.offset));
    float h=bend.z;
    float rise=smoothstep(.31,.80,h), low=1.-rise;
    float slump=1.-smoothstep(.31,.56,h);
    f.height=h;
    f.rise=rise;
    f.team=team;
    f.hurt=contact.w;
    f.cheer=eye.w==team+1.?1.:0.;
    f.pelvis=vec3(.23*bend.x,.205+.535*rise+.18*(h-.76),.23*bend.y-.215*low);
    f.pelvis.xz+=contact.xy*.133;
    f.shoulders=vec3(.69*bend.x,f.pelvis.y+.238+.407*rise+.175*(h-.76),.69*bend.y+.161*low);
    // The neck supports a recognizable, separately tilted face even when
    // the torso has folded forward and both palms are flat on the mat.
    f.center=vec3(.922*bend.x-.067*bend.w,f.shoulders.y+.359+.265*rise+.116*(h-.76),
        .922*bend.y+.09+.204*low+.337*slump);
    f.radii=vec3(.502+.072*low,.34+.155*rise,.448+.041*low);
    float tilt=.194*bend.w+.132*bend.x;
    float yaw=.321*view.x*(1.-stage.z);
    float pitch=.073+.126*(1.-stage.z)+.259*slump;
    mat3 roll=mat3(vec3(cos(tilt),-sin(tilt),0),vec3(sin(tilt),cos(tilt),0),vec3(0,0,1));
    mat3 look=mat3(vec3(cos(yaw),0,sin(yaw)),vec3(0,1,0),vec3(-sin(yaw),0,cos(yaw)));
    mat3 nod=mat3(vec3(1,0,0),vec3(0,cos(pitch),sin(pitch)),vec3(0,-sin(pitch),cos(pitch)));
    f.headFrame=nod*look*roll;
    f.left=arm(f,-1.,arms,wind,grip);
    f.right=arm(f,1.,arms,wind,grip);
    f.leftLeg=leg(f,-1.,contact,arms.w,grip);
    f.rightLeg=leg(f,1.,contact,arms.w,grip);
    return f;
}

vec3 onStage(Pose f,vec3 p) { return f.offset+f.turn*p; }

// One pose per fighter is shared by the distance field, contact shadows
// and adhesive threads. All three follow the same hands and feet.
Pose red,blue;
