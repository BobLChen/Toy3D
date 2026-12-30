// Height-correlated Smith visibility, including the 1/(4*NdotV*NdotL) BRDF denominator.
float smith(float nv, float nl, float a2)
{
    float v = nl * sqrt(nv*nv*(1.0-a2)+a2);
    float l = nv * sqrt(nl*nl*(1.0-a2)+a2);
    return 0.5 / max(1e-7, v+l);
}

vec3 ggxHalf(vec2 xi, float alpha)
{
    float phi = 2.0*PI*xi.x;
    float cosTheta = sqrt((1.0-xi.y)/(1.0+(alpha*alpha-1.0)*xi.y));
    float s = sqrt(max(0.0,1.0-cosTheta*cosTheta));
    return vec3(cos(phi)*s,sin(phi)*s,cosTheta);
}
