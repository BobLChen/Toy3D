// Integral of exp(-height/scale) between two heights along a segment of length d.
// The Taylor limit avoids cancellation for horizontal rays.
float columnDensity(float height, float slope, float d, float scale)
{
    float endHeight=height+slope*d;
    if (max(height,endHeight)<=0.0) return d;
    float lower=min(height,endHeight);
    float underground=lower<0.0 ? d*(-lower)/max(abs(endHeight-height),1e-8) : 0.0;
    float delta=abs(slope)*(d-underground)/scale;
    float factor=delta<0.001 ? 1.0-delta*0.5+delta*delta/6.0 : (1.0-exp(-delta))/delta;
    return underground+(d-underground)*exp(-max(0.0,lower)/scale)*factor;
}

float rayleighPhase(float mu)
{
    return 3.0/(16.0*PI)*(1.0+mu*mu);
}

float miePhase(float mu,float g)
{
    float d=1.0+g*g-2.0*g*clamp(mu,-1.0,1.0);
    return (1.0-g*g)/(4.0*PI*d*sqrt(d));
}
