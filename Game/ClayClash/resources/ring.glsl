vec3 tint(float id)
{
    float t=hash(id);
    return t<.2?coral:t<.4?aqua:t<.57?lemon:t<.73?vec3(.63,.416,.93):
        t<.88?vec3(.11,.84,.701):vec3(1.,.61,.792);
}
float cylinder(vec3 dir,float r,bool back)
{
    float a=dot(dir.xz,dir.xz);
    float b=dot(eye.xz,dir.xz);
    float disc=b*b-a*(dot(eye.xz,eye.xz)-r*r);
    if(disc<0.) return 1000.;
    return (-b+(back?1.:-1.)*sqrt(disc))/a;
}
vec3 grandstand(vec3 ray)
{
    float t=stage.x;
    vec3 p=eye.xyz+ray*cylinder(ray,13.,true);
    float a=atan(p.x,-p.z);
    float h=p.y;
    vec3 sky=mix(vec3(1.,.838,.66),vec3(.228,.662,1.),smoothstep(.35,8.,h));
    float clouds=sin(a*26.+t*.2)*.44+.24*sin(45.*a)+.21*sin(83.*a+t*.4);
    sky=mix(sky,vec3(1.,.965,.896),.91*aa(h-3.61-clouds,.06));
    sky=mix(sky,vec3(.566,.574,.938),aa(h-2.46-.56*cos(14.*a)-.29*sin(29.*a),.09));
    // Festoon lights and pennants suspended behind the stands.
    float rope=4.72-.90*cos(a*9.);
    vec2 flag=vec2(fract(a*16.)-.5,rope-h);
    sky=mix(sky,ink,.71*aa(abs(flag.y)-.025,.045));
    float pennant=max(-flag.y,abs(flag.x)-.39+.47*flag.y);
    sky=mix(sky,tint(8.+floor(a*16.)),aa(pennant,.037));
    if(h>2.35) return sky;
    vec3 fan=vec3(.193,.186,.412);
    for(int row=0;row<4;row++)
    {
        float id=a*18.+.4*float(row);
        float r=floor(id)+123.*float(row);
        vec2 q=vec2((fract(id)-.5)*.72,h-1.75+float(row)*.545-.11*sin(t*7.+r)-.13*hash(r));
        float head=length(q*vec2(1.,.86));
        vec3 face=tint(r)*(.85+.32*q.y-.43*q.x);
        face=mix(face,ink,.89*aa(length((vec2(abs(q.x),q.y)-vec2(.103,.032))*vec2(1.,.66))-.024,.016));
        face+=vec3(.4)*aa(length(q-vec2(-.119,.194))-.046,.026);
        if(row==0) sky=mix(sky,fan,aa(q.y+.095,.04));
        fan=mix(fan,face,aa(head-.289,.023));
    }
    vec3 c=mix(sky,fan,1.-smoothstep(1.82,2.17,h));
    if(h<.28)
    {
        c=vec3(.112,.098,.249)+.055*cos(h*9.);
        float stripe=abs(fract(a*42.-.4*t+h*.48)-.5);
        vec3 led=mix(vec3(.988,.335,.363),vec3(.208,.908,1.),step(.0,sin(8.*a)));
        c=mix(c,led,.86*aa(stripe-.278,.04)*aa(abs(h+.11)-.186,.017));
        c+=cream*.8*aa(abs(h-.194)-.038,.028);
        c+=vec3(.07,.27,.39)*aa(abs(h+.51)-.117,.033);
        if(h<-.8)
        {
            c=vec3(.16,.535,.824)+vec3(.0,.14,.09)*sin(h*.57);
            float spark=abs(fract(2.*h+.67*sin(a*40.+h+t))-.5);
            c+=vec3(.29,.43,.44)*aa(spark-.049,.055)*smoothstep(.3,.88,sin(56.*a+4.*h));
        }
    }
    return mix(c,vec3(.58,.61,.952),.22);
}
float groundContact(vec2 uv,vec3 at,float height)
{
    vec2 d=uv-at.xz;
    float z=max(0.,at.y-height);
    return exp(-dot(d,d)*18./(1.+z*4.))/(1.+z*14.);
}
float shadow(vec2 uv,Pose f)
{
    vec3 core=onStage(f,f.pelvis);
    if(core.y<-.5) return 0.;
    vec2 v=uv-core.xz+sun.xz*(.47+core.y);
    vec2 p=uv-core.xz;
    float broad=.176*exp(-dot(p,p)*2.42)+.19*exp(-dot(v,v)*1.5);
    float body=smoothstep(-.5,.1,core.y)*broad/(1.+max(0.,core.y-.77));
    float soles=groundContact(uv,onStage(f,f.leftLeg.toe),.13)+groundContact(uv,onStage(f,f.rightLeg.toe),.13);
    float hands=groundContact(uv,onStage(f,f.left.hand),.19)+groundContact(uv,onStage(f,f.right.hand),.19);
    return body+(.52*soles+.34*hands)*smoothstep(-.5,0.,f.offset.y);
}
vec3 matColor(vec2 p,float r)
{
    float radius=stage.y;
    float a=atan(p.y,p.x);
    float w=max(.006,.0022*r);
    float x=p.x+.29*p.y;
    vec3 side=mix(vec3(.97,.285,.264),vec3(.032,.608,.937),smoothstep(-.016,.016,x));
    vec3 base=mix(vec3(1.,.821,.64),vec3(.561,.927,.972),smoothstep(-.04,.04,x));
    vec3 c=mix(cream,base,.59+.14*r/radius);
    float grid=length(fract(p*6.)-.5);
    c-=.052*aa(grid-.126,w*6.)*smoothstep(.42,1.,r/radius);
    c=mix(c,side,.33*aa(abs(x)-.055,w));
    float badge=1.09*radius/4.35;
    vec2 q=p/badge;
    c=mix(c,side,.56*aa(abs(r-badge)-.056,w));
    c=mix(c,mix(side,cream,.26),aa(r-badge*.875,w));
    // A white flash on the central medallion.
    float bolt=max(abs(q.x+.45*q.y+.149)-.167,abs(q.y+.233)-.294);
    bolt=min(bolt,max(abs(q.x+.45*q.y-.109)-.143,abs(q.y-.182)-.294));
    c=mix(c,cream,aa(bolt,w));
    float edge=radius-r;
    c=mix(c,side,aa(edge-.456,w));
    c=mix(c,cream,aa(abs(edge-.352)-.055,w));
    c=mix(c,side,.67*aa(abs(edge-.581)-.02,w));
    float dash=abs(fract(40.*a/TAU+edge*.57)-.5);
    c=mix(c,cream,.84*aa(dash-.21,.012)*aa(abs(edge-.169)-.077,w));
    float chevron=abs(fract(a*16./TAU)-.5);
    c=mix(c,side,.48*aa(abs(edge-.827+.56*chevron)-.041,w)*aa(chevron-.237,.019));
    c*=1.-.13*exp(-abs(edge)*5.);
    c+=.12*exp(-abs(edge-.05)*47.);
    if(radius<4.34) c=mix(c,lemon,.48*(1.+sin(stage.x*11.))*aa(edge-.25,w));
    c*=1.-min(.82,shadow(p,red)+shadow(p,blue));
    float grainMask=texelFetch(grain,ivec2(floor(91.*p))&127,0).y;
    return c+vec3(.026*(grainMask-.5))+.055*(1.-r/radius);
}
vec3 arena(vec3 rd,out float far)
{
    far=80.;
    float radius=stage.y;
    if(rd.y<-.0001)
    {
        float t=-eye.y/rd.y;
        vec3 p=eye.xyz+rd*t;
        float r=length(p.xz);
        if(r<=radius)
        {
            far=t;
            return matColor(p.xz,r);
        }
        float wall=cylinder(rd,radius,false);
        p=eye.xyz+rd*wall;
        if(wall>0. && wall<80. && p.y<=0. && p.y> -1.18)
        {
            far=wall;
            float a=atan(p.x,p.z);
            vec3 c=mix(vec3(.824,.165,.24),vec3(.067,.5,.872),step(0.,p.x));
            float v=-p.y;
            if(v<.16 || v>.96) c=lemon;
            else if(v<.23 || v>.85) c=ink;
            else
            {
                c=mix(c,ink,.35);
                float f=abs(fract(a*20./TAU)-.5);
                c*=1.-.51*exp(-f*42.);
                float bulb=length(vec2(f*1.5,(v-.52)));
                c=mix(c,lemon,aa(bulb-.105,.009));
                c=mix(c,cream,aa(bulb-.073,.009));
            }
            c*=.88+.16*cos(v*12.)-.13*p.x/radius;
            return c;
        }
    }
    return grandstand(rd);
}
