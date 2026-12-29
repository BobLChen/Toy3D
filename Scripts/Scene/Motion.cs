namespace Toy3D.Scripts;

public static class Motion
{
    // Editor passes the preview clock (including pause/step). Player passes its own elapsed time.
    public static TriangleTransform Evaluate(TriangleTransform input, double seconds, bool preview)
    {
        float angle = preview ? (float)(seconds * 45 % 360) : 0;
        return input with { RotationDegrees = input.RotationDegrees + angle };
    }
}
