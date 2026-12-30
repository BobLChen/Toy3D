using Toy3D.Assets;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Times are in seconds. Start is relative to the timeline, offset to the source file.</summary>
public readonly record struct TimelineClip(AssetKind Kind, Guid Asset, double Start, double Length, double Offset = 0)
{
    public double End => Start + Length;
}

public sealed partial class TimelineTrack
{
    public const int MaxClips = 256;
    [EngineProperty(Hidden = true)] private AssetKind[] MediaKinds { get; set; } = [];
    [EngineProperty(Hidden = true)] private Guid[] MediaAssets { get; set; } = [];
    [EngineProperty(Hidden = true)] private double[] ClipStarts { get; set; } = [];
    [EngineProperty(Hidden = true)] private double[] ClipLengths { get; set; } = [];
    [EngineProperty(Hidden = true)] private double[] ClipOffsets { get; set; } = [];
    public int ClipCount => MediaAssets.Length;
    private AnimationPlayer? _motion;
    private AudioSource? _sound;
    private int _soundIndex = -1;

    public TimelineClip ClipAt(int i) =>
        new(MediaKinds[i], MediaAssets[i], ClipStarts[i], ClipLengths[i], ClipOffsets[i]);

    public int AddClip(TimelineClip clip) => ReplaceClip(-1, clip);

    public int EditClip(int index, TimelineClip clip)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)ClipCount);
        return ReplaceClip(index, clip);
    }

    public void RemoveClip(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)ClipCount);
        ReplaceClip(index, null);
    }

    private int ReplaceClip(int index, TimelineClip? next)
    {
        var clips = new List<TimelineClip>(ClipCount + 1);
        for (int i = 0; i < ClipCount; ++i)
            if (i != index) clips.Add(ClipAt(i));
        if (next.HasValue) clips.Add(next.Value);
        clips.Sort(static (a, b) => a.Start == b.Start ? a.Kind.CompareTo(b.Kind) : a.Start.CompareTo(b.Start));
        ValidateClips(clips.Count, i => clips[i]);
        ReleaseMedia();
        MediaKinds = clips.Select(c => c.Kind).ToArray();
        MediaAssets = clips.Select(c => c.Asset).ToArray();
        ClipStarts = clips.Select(c => c.Start).ToArray();
        ClipLengths = clips.Select(c => c.Length).ToArray();
        ClipOffsets = clips.Select(c => c.Offset).ToArray();
        return next.HasValue ? clips.IndexOf(next.Value) : -1;
    }

    private void ValidateMedia()
    {
        if (ClipCount != MediaKinds.Length || ClipCount != ClipStarts.Length ||
            ClipCount != ClipLengths.Length || ClipCount != ClipOffsets.Length)
            throw new InvalidDataException("Mismatched timeline clip fields.");
        if (ClipCount != 0) ValidateClips(ClipCount, ClipAt);
    }

    private void ValidateClips(int count, Func<int, TimelineClip> read)
    {
        if (count > MaxClips) throw new InvalidDataException("Too many clips on one timeline track.");
        double duration = Director?.Get<Timeline>()?.Duration ?? Timeline.MaxSeconds;
        double last = 0, sound = 0, motion = 0;
        for (int i = 0; i < count; ++i)
        {
            var c = read(i);
            if (c.Kind is not (AssetKind.Animation or AssetKind.Audio) || c.Asset == Guid.Empty ||
                !(c.Start >= last && c.Length >= 0.0001 && c.End <= duration + 1e-9 &&
                  c.Offset >= 0 && c.Offset + c.Length <= Timeline.MaxSeconds))
                throw new InvalidDataException("Choose a valid media asset and a clip inside the timeline.");
            ref double end = ref (c.Kind == AssetKind.Animation ? ref motion : ref sound);
            if (c.Start + 1e-9 < end) throw new InvalidDataException("Clips of the same kind cannot overlap on one node.");
            end = c.End;
            last = c.Start;
        }
    }

    internal bool Controls(AssetKind kind) => Enabled && Director is { ActiveInHierarchy: true } node &&
        node.Get<Timeline>() is { Enabled: true } && Array.IndexOf(MediaKinds, kind) >= 0;

    internal void SampleMedia(double time, float speed, bool seek)
    {
        int sound = -1, motion = -1;
        for (int i = 0; i < ClipCount && ClipStarts[i] <= time; i++)
        {
            if (time >= ClipStarts[i] + ClipLengths[i]) continue;
            if (MediaKinds[i] == AssetKind.Audio) sound = i;
            else motion = i;
        }
        if (motion >= 0 && Node.Get<AnimationPlayer>() is { IsAlive: true, Enabled: true } player)
        {
            var clip = ClipAt(motion);
            if (player.TimelineOwner != this || player.ActiveClip != clip.Asset)
            {
                player.Play(clip.Asset);
                player.TimelineOwner = this;
            }
            _motion = player;
            player.Pause(true);
            player.Seek(clip.Offset + (time - clip.Start));
        }
        else ReleaseMotion();

        if (speed > 0 && sound >= 0 && Node.Get<AudioSource>() is { IsAlive: true, Enabled: true } source)
        {
            var clip = ClipAt(sound);
            double at = clip.Offset + (time - clip.Start);
            // The driver queues up to four buffers. Correct larger clock jumps, not normal look-ahead.
            if (_sound != source || _soundIndex != sound || seek || source.TimelineOwner == this &&
                (source.TimelineRate != speed || Math.Abs(source.Time - at) > Math.Max(0.15, 0.15 * speed)))
            {
                source.PlaySection(this, clip.Asset, at, clip.Offset + clip.Length, speed);
                _sound = source;
                _soundIndex = sound;
            }
        }
        else ReleaseAudio();
    }

    internal void ReleaseAudio()
    {
        if (_sound?.TimelineOwner == this) _sound.Stop();
        _sound = null;
        _soundIndex = -1;
    }

    private void ReleaseMotion()
    {
        if (_motion?.TimelineOwner == this) _motion.ReleaseTimelinePose();
        _motion = null;
    }

    internal void ReleaseMedia()
    {
        ReleaseAudio();
        ReleaseMotion();
    }
}
