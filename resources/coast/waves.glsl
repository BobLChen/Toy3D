const int waveGrid=128;
const int waveCount=waveGrid*waveGrid;
const float tileLength=48.0;

int waveIndex(ivec2 p)
{
    ivec2 t=p&(waveGrid-1);
    return t.y*waveGrid+t.x;
}

vec4 sampleWave(vec2 p,int start)
{
    vec2 grid=fract(p/tileLength)*float(waveGrid);
    ivec2 cell=ivec2(floor(grid));
    vec2 f=fract(grid);
    vec4 a=waves.samples[start+waveIndex(cell)];
    vec4 b=waves.samples[start+waveIndex(cell+ivec2(1,0))];
    vec4 c=waves.samples[start+waveIndex(cell+ivec2(0,1))];
    vec4 d=waves.samples[start+waveIndex(cell+1)];
    return mix(mix(a,b,f.x),mix(c,d,f.x),f.y);
}

vec3 fourier(vec2 p)
{
    vec2 grid=fract(p/tileLength)*float(waveGrid);
    ivec2 cell=ivec2(floor(grid));
    vec2 f=fract(grid);
    float a=waves.samples[waveIndex(cell)].x, b=waves.samples[waveIndex(cell+ivec2(1,0))].x;
    float c=waves.samples[waveIndex(cell+ivec2(0,1))].x, d=waves.samples[waveIndex(cell+1)].x;
    return vec3(mix(mix(a,b,f.x),mix(c,d,f.x),f.y),
        vec2(mix(b-a,d-c,f.y),mix(c-a,d-b,f.x))*(float(waveGrid)/tileLength));
}

vec3 spectralWaves(vec2 p,float distance)
{
    vec3 wave=fourier(p)*0.68;
    wave+=fourier(p*3.94+scene.eyeTime.w*0.26)*vec3(0.08,0.3152,0.3152);
    wave+=fourier(p*18.3-scene.eyeTime.w*0.31)*vec3(0.013,0.2379,0.2379)*(1.0-smoothstep(30.0,130.0,distance));
    return wave*scene.sea.y;
}

void harmonic(vec2 p,vec2 dir,float wavelength,float steepness,
    inout vec3 wave,inout vec2 displacement,inout mat2 jacobian)
{
    float k=2.0*PI/wavelength;
    float theta=dot(dir,p)*k-sqrt(9.81*k)*scene.eyeTime.w;
    float q=scene.sea.y*steepness;
    float horizontal=q*scene.waveParameters.x;
    wave+=vec3(q*sin(theta)/k,q*cos(theta)*dir);
    displacement+=dir*(horizontal*cos(theta)/k);
    jacobian-=outerProduct(dir,dir)*(horizontal*sin(theta));
}

vec3 gerstner(vec2 target)
{
    vec2 p=target;
    vec3 wave;
    mat2 inverseJ;
    // Bound the sum of steepness coefficients below one so the surface has no folds.
    float steepness=min(1.0,0.9/max(0.001,scene.sea.y*scene.waveParameters.x*0.272));
    for (int i=0;i<3;i++)
    {
        mat2 J=mat2(1.0);
        vec2 displacement=vec2(0);
        wave=vec3(0);
        harmonic(p,vec2(0.6,0.8),11.83,0.092*steepness,wave,displacement,J);
        harmonic(p,vec2(-0.8,0.6),6.3,0.098*steepness,wave,displacement,J);
        harmonic(p,vec2(0.28,0.96),2.92,0.082*steepness,wave,displacement,J);
        inverseJ=inverse(J);
        p-=inverseJ*(p+displacement-target);
    }
    return vec3(wave.x,transpose(inverseJ)*wave.yz);
}

vec3 seaSurface(vec2 p,float distance)
{
    vec3 wave=vec3(0);
    if ((int(scene.sea.w)&2)!=0) wave=gerstner(p);
    if ((int(scene.sea.w)&1)!=0) wave+=spectralWaves(p,distance);
    return wave;
}

int foamBank() { return waveCount*(1+(int(scene.jitter.z)&1)); }
