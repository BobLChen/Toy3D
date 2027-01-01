using System.Numerics;

namespace Toy3D.Scenes;

public sealed partial class FullBodyIK
{
    private readonly record struct Row(Vector3 Point, Vector3 Axis, bool Orientation);
    private Row[] _rows = [];
    private double[] _normal = [], _residual = [];
    private readonly record struct Column(int Row, Vector3 Value);
    private Column[] _columns = [];
    private readonly int[] _firstRow = new int[MaxGoals + 1];

    private void Optimize()
    {
        int n = 0;
        for (int i = 0; i < _goals.Count; i++)
        {
            _firstRow[i] = n;
            var goal = _goals[i];
            n += (goal.Translate ? 3 : 0) + (goal.Orient ? 3 : 0);
        }
        _firstRow[_goals.Count] = n;
        if (_rows.Length < n)
        {
            _rows = new Row[n];
            _residual = new double[n];
            _columns = new Column[n];
            _normal = new double[n * n];
        }
        if (Evaluate(n)) return;
        // An exactly straight arm has no first-order motion along its own axis.
        foreach (var joint in _bones)
        {
            if (joint.Preferred != default) Turn(joint, joint.Preferred);
            Forward(joint);
        }
        while (!Evaluate(n) && IterationsUsed < Iterations)
        {
            bool shift = MaxRootShift > 0 && RootMobility > 0;
            if (shift) Accumulate(null, n);
            foreach (var joint in _bones)
                if (joint.Mobility > 0) Accumulate(joint, n);
            SolvePositiveDefinite(n);
            if (shift)
            {
                RootShift += Update(null);
                float length = RootShift.Length();
                if (length > MaxRootShift) RootShift *= MaxRootShift / length;
            }
            foreach (var joint in _bones)
            {
                if (joint.Mobility == 0) continue;
                var axis = Update(joint);
                float length = axis.Length();
                if (length > 0.45f) axis *= 0.45f / length;
                var parent = joint.Parent < 0 ? null : _bones[joint.Parent];
                axis = Vector3.Transform(axis, Quaternion.Conjugate(parent?.World ?? _parent.Rotation));
                // Rotation vectors are axial vectors. Under an X reflection, Y and Z change sign.
                if ((parent?.Scale ?? _parent.Scale).X < 0) axis = new(axis.X, -axis.Y, -axis.Z);
                Turn(joint, Vector3.Transform(axis, Quaternion.Conjugate(joint.Local)));
            }
            foreach (var joint in _bones) Forward(joint);
            IterationsUsed++;
        }
    }

    private bool Evaluate(int n)
    {
        Array.Clear(_normal, 0, n * n);
        PositionError = RotationError = 0;
        int r = 0;
        foreach (var goal in _goals)
        {
            var tip = _bones[goal.Tip];
            if (goal.Translate)
            {
                Vector3 error = goal.Position - tip.Position;
                PositionError = Math.Max(PositionError, error.Length());
                Add(error, false, goal, tip);
            }
            if (goal.Orient)
            {
                var delta = Quaternion.Normalize(goal.Rotation * Quaternion.Conjugate(tip.World));
                if (delta.W < 0) delta = -delta;
                var vector = new Vector3(delta.X, delta.Y, delta.Z);
                float sine = vector.Length();
                float angle = 2 * MathF.Atan2(sine, delta.W);
                RotationError = Math.Max(RotationError, angle);
                Add(sine > 1e-8f ? vector * (angle / sine) : default, true, goal, tip);
            }
        }
        return Math.Max(PositionError, RotationError) <= Tolerance;

        void Add(Vector3 error, bool orientation, Goal goal, Bone tip)
        {
            for (int i = 0; i < 3; ++i, ++r)
            {
                var axis = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
                _rows[r] = new(tip.Position, axis, orientation);
                _residual[r] = error[i];
                _normal[r * n + r] = (double)Damping * Damping / goal.Priority;
            }
        }
    }

    private Vector3 Derivative(in Row row, Bone? joint)
    {
        if (joint == null) return row.Orientation ? default : row.Axis * RootMobility;
        return (row.Orientation ? row.Axis : Vector3.Cross(row.Point - joint.Position, row.Axis)) * joint.Mobility;
    }

    // Goals occupy contiguous groups of three or six rows. Visit set bits in
    // goal order to keep the original accumulation order for shared chains.
    private int GoalMask(Bone? joint) => joint?.Mask ?? (1 << _goals.Count) - 1;

    private void Accumulate(Bone? joint, int n)
    {
        int count = 0;
        for (int mask = GoalMask(joint); mask != 0; mask &= mask - 1)
        {
            int goal = BitOperations.TrailingZeroCount(mask);
            for (int i = _firstRow[goal]; i < _firstRow[goal + 1]; i++)
            {
                var a = Derivative(_rows[i], joint);
                if (a == default) continue;
                _columns[count++] = new(i, a);
                for (int j = 0; j < count; j++)
                {
                    var b = _columns[j].Value;
                    _normal[i * n + _columns[j].Row] += (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
                }
            }
        }
    }

    private Vector3 Update(Bone? joint)
    {
        double x = 0, y = 0, z = 0;
        for (int mask = GoalMask(joint); mask != 0; mask &= mask - 1)
        {
            int goal = BitOperations.TrailingZeroCount(mask);
            for (int i = _firstRow[goal]; i < _firstRow[goal + 1]; i++)
            {
                var v = Derivative(_rows[i], joint);
                x += v.X * _residual[i];
                y += v.Y * _residual[i];
                z += v.Z * _residual[i];
            }
        }
        return new Vector3((float)x, (float)y, (float)z) * (joint?.Mobility ?? RootMobility);
    }

    private static void Turn(Bone joint, Vector3 axis)
    {
        float angle = axis.Length();
        if (angle < 1e-8f) return;
        var candidate = Quaternion.Normalize(joint.Local * Quaternion.CreateFromAxisAngle(axis / angle, angle));
        if (joint.Limit < MathF.PI)
        {
            var original = Quaternion.Normalize(joint.Original);
            float distance = 2 * MathF.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(original, candidate))));
            if (distance > joint.Limit)
                candidate = Quaternion.Normalize(Quaternion.Slerp(original, candidate, joint.Limit / distance));
        }
        joint.Local = candidate;
    }

    // In-place Cholesky factorization and triangular substitutions for the damped system.
    private void SolvePositiveDefinite(int n)
    {
        var a = _normal;
        var b = _residual;
        for (int i = 0; i < n; ++i)
        {
            for (int j = 0; j <= i; ++j)
            {
                double d = a[i * n + j];
                for (int k = 0; k < j; ++k) d -= a[i * n + k] * a[j * n + k];
                if (i == j && !(d > 0 && double.IsFinite(d)))
                    throw new InvalidDataException("Invalid full-body IK scale or damping.");
                a[i * n + j] = i == j ? Math.Sqrt(d) : d / a[j * n + j];
            }
            for (int j = 0; j < i; ++j) b[i] -= a[i * n + j] * b[j];
            b[i] /= a[i * n + i];
        }
        for (int i = n - 1; i >= 0; --i)
        {
            for (int j = i + 1; j < n; ++j) b[i] -= a[j * n + i] * b[j];
            b[i] /= a[i * n + i];
        }
    }
}
