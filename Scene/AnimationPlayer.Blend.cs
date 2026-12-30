using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum BlendDriver { Parameter, GroundSpeed, Horizontal, Vertical, LocalRightSpeed, LocalForwardSpeed }

/// <summary>Phase-synchronised 1D or triangulated 2D blend tree. Only contributing clips are leased.</summary>
public sealed partial class AnimationPlayer
{
    public const int MaxBlendClips = 32;
    [EngineProperty(Hidden = true)] public Guid[] BlendClips { get; set; } = [];
    [EngineProperty(Hidden = true)] public float[] Thresholds { get; set; } = [];
    [EngineProperty(Hidden = true)] public Vector2[] BlendPoints { get; set; } = [];
    [EngineProperty] public BlendDriver Driver { get; set; }
    [EngineProperty] public BlendDriver DriverY { get; set; }
    [EngineProperty(Step = 0.01)] public float ParameterY { get; set; }
    public bool TwoDimensional => BlendPoints.Length != 0;
    public Vector2 CurrentPoint => new(CurrentParameter, CurrentParameterY);
    public float CurrentParameterY { get; private set; }
    public Guid ThirdClip { get; private set; }
    public float ThirdWeight { get; private set; }
    public float PrimaryWeight => MathF.Max(0, 1 - UpperWeight - ThirdWeight);
    private BlendSpace2D? _space;
    private AssetLease<ModelAnimation>? _third;
    private float? _overrideY;
    [EngineProperty(Step = 0.01)] public float Parameter { get; set; }
    public float CurrentParameter { get; private set; }
    public Guid UpperClip { get; private set; }
    public float UpperWeight { get; private set; }
    public bool Blending { get; private set; }
    private AssetLease<ModelAnimation>? _upper;
    private float? _override;

    internal void ValidateBlend()
    {
        if (MotionMatching && (BlendClips.Length == 0 || MotionRoot < -1 || !(PoseWeight is >= 0 and <= 2) ||
            !(BlendSeconds >= 0 && float.IsFinite(BlendSeconds)) || !(Speed is >= 0 and <= 16)))
            throw new InvalidDataException("Motion matching requires a configured tree and valid search settings.");
        if (TwoDimensional)
        {
            if (BlendPoints.Length != BlendClips.Length || Thresholds.Length != 0 || !Enum.IsDefined(Driver) ||
                !Enum.IsDefined(DriverY) || !float.IsFinite(Parameter) || !float.IsFinite(ParameterY) ||
                Array.IndexOf(BlendClips, Guid.Empty) >= 0)
                throw new InvalidDataException("Expected one animation per blend point and two valid inputs.");
            if (_space == null || !_space.Matches(BlendPoints)) _space = new(BlendPoints);
            return;
        }
        _space = null;
        if (BlendClips.Length != Thresholds.Length || BlendClips.Length is 1 or > MaxBlendClips ||
            !Enum.IsDefined(Driver) || !float.IsFinite(Parameter))
            throw new InvalidDataException("A blend tree requires 2–32 clips with matching thresholds.");
        for (int i = 0; i < Thresholds.Length; i++)
            if (BlendClips[i] == Guid.Empty || !float.IsFinite(Thresholds[i]) || i > 0 && Thresholds[i] <= Thresholds[i - 1])
                throw new InvalidDataException("Select a clip for each strictly increasing threshold.");
    }

    private float Input(bool y = false)
    {
        if ((y ? _overrideY : _override) is { } manual) return manual;
        var driver = y ? DriverY : Driver;
        if (driver == BlendDriver.Parameter) return y ? ParameterY : Parameter;
        CharacterMotor? motor = null;
        for (var at = Node; at != null && motor == null; at = at.Parent) motor = at.Get<CharacterMotor>();
        if (driver is BlendDriver.LocalRightSpeed or BlendDriver.LocalForwardSpeed)
        {
            if (motor == null) return 0;
            var axis = driver == BlendDriver.LocalRightSpeed ? Vector3.UnitX : -Vector3.UnitZ;
            var direction = Vector3.TransformNormal(axis, motor.Node.World) with { Y = 0 };
            return direction.LengthSquared() < 1e-10f ? 0 : Vector3.Dot(motor.Velocity, Vector3.Normalize(direction));
        }
        if (driver == BlendDriver.GroundSpeed)
            return motor == null ? 0 : (motor.Velocity with { Y = 0 }).Length();
        return Node.Scene.Input.Axis(driver == BlendDriver.Horizontal ? "Horizontal" : "Vertical", motor?.InputPlayer ?? 1);
    }

    public void PlayBlend(float blendSeconds = 0)
    {
        if (!(blendSeconds >= 0 && float.IsFinite(blendSeconds))) throw new ArgumentOutOfRangeException(nameof(blendSeconds));
        bool fade = _current != null;
        SelectBlend(Input(), start: true);
        TimelineOwner = null;
        CapturePose(fade ? blendSeconds : 0);
        Blending = Playing = true;
        if (!MotionMatching) Time = 0;
        Pose();
        _motion?.Observe(0);
        ApplySkin();
    }

    /// <summary>Sample a new parameter at the current normalized time, including while paused.</summary>
    public void SetParameter(float value)
    {
        if (TwoDimensional) throw new InvalidOperationException("Use SetPoint for 2D animation.");
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (Blending) SelectBlend(value);
        Parameter = value;
        if (!Blending) return;
        Pose();
        if (!Playing) _motion?.Observe(0);
        ApplySkin();
    }

    public void OverrideParameter(float? value)
    {
        if (!Blending) throw new InvalidOperationException("Start a blend tree before previewing it.");
        if (value.HasValue && !float.IsFinite(value.Value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (TwoDimensional && value != null) throw new InvalidOperationException("Use OverridePoint for 2D animation.");
        _override = value;
        _overrideY = null;
        SelectBlend(Input());
        Pose();
        if (!Playing) _motion?.Observe(0);
        ApplySkin();
    }

    public void SetPoint(Vector2 value)
    {
        if (!TwoDimensional) throw new InvalidOperationException("Configure a 2D blend tree first.");
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y)) throw new ArgumentOutOfRangeException(nameof(value));
        if (Blending) SelectBlend(value.X, value.Y);
        Parameter = value.X;
        ParameterY = value.Y;
        if (!Blending) return;
        Pose();
        if (!Playing) _motion?.Observe(0);
        ApplySkin();
    }

    public void OverridePoint(Vector2? point)
    {
        if (!Blending || !TwoDimensional) throw new InvalidOperationException("Start a 2D tree before previewing it.");
        if (point.HasValue && (!float.IsFinite(point.Value.X) || !float.IsFinite(point.Value.Y)))
            throw new ArgumentOutOfRangeException(nameof(point));
        _override = point?.X;
        _overrideY = point?.Y;
        SelectBlend(Input());
        Pose();
        if (!Playing) _motion?.Observe(0);
        ApplySkin();
    }

    private void SelectBlend(float value, float? y = null, bool start = false, double? elapsed = null)
    {
        ValidateBlend();
        if (!float.IsFinite(value) || BlendClips.Length == 0) throw new InvalidOperationException("Missing blend tree or input.");
        if (MotionMatching)
        {
            SelectMotion(new(value, TwoDimensional ? y ?? Input(true) : 0), start, elapsed);
            return;
        }
        _motion = null;
        if (_space != null)
        {
            float vertical = y ?? Input(true);
            var (triangle, weights) = _space.Sample(new(value, vertical));
            Span<int> indices = stackalloc int[] { triangle.A, triangle.B, triangle.C };
            Span<Guid> ids = stackalloc Guid[3];
            Span<float> amounts = stackalloc float[3];
            ids.Clear();
            amounts.Clear();
            int count = 0;
            for (int i = 0; i < 3; i++)
            {
                if (weights[i] <= 1e-7f) continue;
                Guid clip = BlendClips[indices[i]];
                int at = ids[..count].IndexOf(clip);
                if (at < 0) { at = count++; ids[at] = clip; }
                amounts[at] += weights[i];
            }
            float total = amounts[0] + amounts[1] + amounts[2];
            SelectClips(ids[0], ids[1], ids[2], amounts[1] / total, amounts[2] / total);
            CurrentParameter = value;
            CurrentParameterY = vertical;
            return;
        }
        int upper = Array.BinarySearch(Thresholds, value);
        int lower = upper;
        if (upper < 0)
        {
            upper = ~upper;
            lower = Math.Max(0, upper - 1);
            upper = Math.Min(Thresholds.Length - 1, upper);
        }
        var a = BlendClips[lower];
        var b = a == BlendClips[upper] ? Guid.Empty : BlendClips[upper];
        float weight = b == Guid.Empty ? 0 : (float)(((double)value - Thresholds[lower]) /
            ((double)Thresholds[upper] - Thresholds[lower]));
        SelectClips(a, b, default, weight, 0);
        CurrentParameter = value;
        CurrentParameterY = 0;
    }

    private void SelectClips(Guid a, Guid b, Guid c, float weight, float thirdWeight, bool refresh = false)
    {
        double phase = Duration > 0 ? Time / Duration : 0;
        if (refresh || a != ActiveClip || b != UpperClip || c != ThirdClip)
        {
            var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Blending requires a playing project.");
            var first = assets.AcquireAnimation(a);
            AssetLease<ModelAnimation>? second = null, third = null;
            try
            {
                if (b != Guid.Empty) second = assets.AcquireAnimation(b);
                if (c != Guid.Empty) third = assets.AcquireAnimation(c);
                if (first.Value.Duration <= 0 || second?.Value.Duration <= 0 || third?.Value.Duration <= 0)
                    throw new InvalidDataException("Blend clips must have a positive duration.");
            }
            catch
            {
                first.Dispose();
                second?.Dispose();
                third?.Dispose();
                throw;
            }
            _current?.Dispose();
            _upper?.Dispose();
            _third?.Dispose();
            _third = third;
            ThirdClip = c;
            _current = first;
            _upper = second;
            ActiveClip = a;
            UpperClip = b;
        }
        UpperWeight = weight;
        ThirdWeight = thirdWeight;
        Time = phase * Duration;
    }

    private void ClearBlend()
    {
        _motion = null;
        _upper?.Dispose();
        _upper = null;
        _third?.Dispose();
        _third = null;
        ThirdClip = default;
        ThirdWeight = 0;
        _overrideY = null;
        UpperClip = default;
        UpperWeight = 0;
        Blending = false;
        _override = null;
    }
}
