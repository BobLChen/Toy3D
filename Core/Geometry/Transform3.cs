using System.Numerics;

namespace Toy3D.Core.Geometry;

public readonly record struct Transform3(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static Transform3 Identity => new(Vector3.Zero, Quaternion.Identity, Vector3.One);

    /// <summary>Check the pose before applying it without constructing the matrix.</summary>
    public void Validate()
    {
        float squared = Rotation.LengthSquared();
        if (!Finite(Position) || !Finite(Scale) ||
            Scale.X == 0 || Scale.Y == 0 || Scale.Z == 0 ||
            !float.IsFinite(squared) || squared < 1e-12f)
            throw new ArgumentException("Expected a finite invertible transform.");
    }

    public Matrix4x4 Matrix
    {
        get
        {
            Validate();
            if (Rotation == Quaternion.Identity)
            {
                var scaled = Matrix4x4.CreateScale(Scale);
                scaled.Translation = Position;
                return scaled;
            }
            // Row-vector S * R * T scales each basis row independently.
            var result = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Rotation));
            result.M11 *= Scale.X; result.M12 *= Scale.X; result.M13 *= Scale.X;
            result.M21 *= Scale.Y; result.M22 *= Scale.Y; result.M23 *= Scale.Y;
            result.M31 *= Scale.Z; result.M32 *= Scale.Z; result.M33 *= Scale.Z;
            result.Translation = Position;
            return result;
        }
    }

    public static Transform3 FromMatrix(Matrix4x4 matrix)
    {
        if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position))
            throw new ArgumentException("Cannot represent this transform without shear.", nameof(matrix));
        var result = new Transform3(position, rotation, scale);
        var expected = result.Matrix;
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
            if (!float.IsFinite(matrix[i, j]) ||
                MathF.Abs(matrix[i, j] - expected[i, j]) > 0.0001f * MathF.Max(1, MathF.Abs(expected[i, j])))
                throw new ArgumentException("Cannot represent this transform without shear.", nameof(matrix));
        return result;
    }

    public static Matrix4x4 Inverse(Matrix4x4 matrix) => Matrix4x4.Invert(matrix, out var inverse)
        ? inverse : throw new ArgumentException("Singular matrix.", nameof(matrix));

    internal static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
