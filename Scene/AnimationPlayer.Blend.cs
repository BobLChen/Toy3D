using Toy3D.Assets;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum BlendDriver { Parameter, GroundSpeed, Horizontal, Vertical }

/// <summary>Phase-synchronised 1D blend tree. Only the two clips surrounding the parameter are leased.</summary>
public sealed partial class AnimationPlayer
{
    public const int MaxBlendClips = 32;
    [EngineProperty(Hidden = true)] public Guid[] BlendClips { get; set; } = [];
    [EngineProperty(Hidden = true)] public float[] Thresholds { get; set; } = [];
    [EngineProperty] public BlendDriver Driver { get; set; }
    [EngineProperty(Step = 0.01)] public float Parameter { get; set; }
    public float CurrentParameter { get; private set; }
    public Guid UpperClip { get; private set; }
    public float UpperWeight { get; private set; }
    public bool Blending { get; private set; }
    private AssetLease<ModelAnimation>? _upper;
    private float? _override;

    internal void ValidateBlend()
    {
        if (BlendClips.Length != Thresholds.Length || BlendClips.Length is 1 or > MaxBlendClips ||
            !Enum.IsDefined(Driver) || !float.IsFinite(Parameter))
            throw new InvalidDataException("A blend tree requires 2–32 clips with matching thresholds.");
        for (int i = 0; i < Thresholds.Length; i++)
            if (BlendClips[i] == Guid.Empty || !float.IsFinite(Thresholds[i]) || i > 0 && Thresholds[i] <= Thresholds[i - 1])
                throw new InvalidDataException("Select a clip for each strictly increasing threshold.");
    }

    private float Input()
    {
        if (_override is { } manual) return manual;
        if (Driver == BlendDriver.Parameter) return Parameter;
        CharacterMotor? motor = null;
        for (var at = Node; at != null && motor == null; at = at.Parent) motor = at.Get<CharacterMotor>();
        if (Driver == BlendDriver.GroundSpeed)
            return motor == null ? 0 : (motor.Velocity with { Y = 0 }).Length();
        return Node.Scene.Input.Axis(Driver == BlendDriver.Horizontal ? "Horizontal" : "Vertical", motor?.InputPlayer ?? 1);
    }

    public void PlayBlend(float blendSeconds = 0)
    {
        if (!(blendSeconds >= 0 && float.IsFinite(blendSeconds))) throw new ArgumentOutOfRangeException(nameof(blendSeconds));
        bool fade = _current != null;
        SelectPair(Input());
        CapturePose(fade ? blendSeconds : 0);
        Blending = Playing = true;
        Time = 0;
        Pose();
        ApplySkin();
    }

    /// <summary>Sample a new parameter at the current normalized time, including while paused.</summary>
    public void SetParameter(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (Blending) SelectPair(value);
        Parameter = value;
        if (!Blending) return;
        Pose();
        ApplySkin();
    }

    public void OverrideParameter(float? value)
    {
        if (!Blending) throw new InvalidOperationException("Start a blend tree before previewing it.");
        if (value.HasValue && !float.IsFinite(value.Value)) throw new ArgumentOutOfRangeException(nameof(value));
        _override = value;
        SelectPair(Input());
        Pose();
        ApplySkin();
    }

    private void SelectPair(float value)
    {
        ValidateBlend();
        if (!float.IsFinite(value) || BlendClips.Length == 0) throw new InvalidOperationException("Missing blend tree or input.");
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
        double phase = Duration > 0 ? Time / Duration : 0;
        if (a != ActiveClip || b != UpperClip)
        {
            var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Blending requires a playing project.");
            var first = assets.AcquireAnimation(a);
            AssetLease<ModelAnimation>? second = null;
            try
            {
                if (b != Guid.Empty) second = assets.AcquireAnimation(b);
                if (first.Value.Duration <= 0 || second?.Value.Duration <= 0)
                    throw new InvalidDataException("Blend clips must have a positive duration.");
            }
            catch
            {
                first.Dispose();
                second?.Dispose();
                throw;
            }
            _current?.Dispose();
            _upper?.Dispose();
            _current = first;
            _upper = second;
            ActiveClip = a;
            UpperClip = b;
        }
        CurrentParameter = value;
        UpperWeight = weight;
        Time = phase * Duration;
    }

    private void ClearBlend()
    {
        _upper?.Dispose();
        _upper = null;
        UpperClip = default;
        UpperWeight = 0;
        Blending = false;
        _override = null;
    }
}
