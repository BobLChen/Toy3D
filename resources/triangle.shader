Shader "Toy3D/Triangle"
{
    Properties
    {
        tint ("Tint", Color) = (1, 1, 1, 1)
        exposure ("Exposure", Range(0, 4)) = 1
        saturation ("Saturation", Range(0, 2)) = 1
    }

    Defines
    {
        CLAMP_OUTPUT = 1
    }

    Pass "Forward"
    {
        Vertex "triangle.vert"
        Fragment "triangle.frag"
    }
}
