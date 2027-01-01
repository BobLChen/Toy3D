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
    private short[] _previousOther = [];
    private bool _indexed;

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
        int at = ValidateClips(index, next);
        var clip = next.GetValueOrDefault();
        ReleaseMedia();
        _indexed = false;
        MediaKinds = Splice(MediaKinds, index, at, clip.Kind);
        MediaAssets = Splice(MediaAssets, index, at, clip.Asset);
        ClipStarts = Splice(ClipStarts, index, at, clip.Start);
        ClipLengths = Splice(ClipLengths, index, at, clip.Length);
        ClipOffsets = Splice(ClipOffsets, index, at, clip.Offset);
        return at;
    }

    private static T[] Splice<T>(T[] values, int from, int to, T value)
    {
        if (from < 0)
        {
            var result = new T[values.Length + 1];
            Array.Copy(values, result, to);
            result[to] = value;
            Array.Copy(values, to, result, to + 1, values.Length - to);
            return result;
        }
        if (to < 0)
        {
            var result = new T[values.Length - 1];
            Array.Copy(values, result, from);
            Array.Copy(values, from + 1, result, from, result.Length - from);
            return result;
        }
        if (from < to) Array.Copy(values, from + 1, values, from, to - from);
        if (from > to) Array.Copy(values, to, values, to + 1, from - to);
        values[to] = value;
        return values;
    }

    private void ValidateMedia()
    {
        if (ClipCount != MediaKinds.Length || ClipCount != ClipStarts.Length ||
            ClipCount != ClipLengths.Length || ClipCount != ClipOffsets.Length)
            throw new InvalidDataException("Mismatched timeline clip fields.");
        if (ClipCount != 0) ValidateClips(-1, null);
        _indexed = false;
    }

    // Merge the candidate into the ordered stream during validation. An invalid
    // move must leave all serialized columns and any playing media untouched.
    private int ValidateClips(int remove, TimelineClip? insert)
    {
        int count = ClipCount - (remove >= 0 ? 1 : 0) + (insert.HasValue ? 1 : 0);
        if (count > MaxClips) throw new InvalidDataException("Too many clips on one timeline track.");
        double duration = Director?.Get<Timeline>()?.Duration ?? Timeline.MaxSeconds;
        double last = 0, sound = 0, motion = 0;
        int at = -1, source = 0;
        for (int i = 0; i < count; ++i)
        {
            if (source == remove) ++source;
            TimelineClip c;
            if (at < 0 && insert is { } next && (source == ClipCount || next.Start < ClipStarts[source] ||
                next.Start == ClipStarts[source] && next.Kind < MediaKinds[source]))
            {
                at = i;
                c = next;
            }
            else c = ClipAt(source++);
            if (c.Kind is not (AssetKind.Animation or AssetKind.Audio) || c.Asset == Guid.Empty ||
                !(c.Start >= last && c.Length >= 0.0001 && c.End <= duration + 1e-9 &&
                  c.Offset >= 0 && c.Offset + c.Length <= Timeline.MaxSeconds))
                throw new InvalidDataException("Choose a valid media asset and a clip inside the timeline.");
            ref double end = ref (c.Kind == AssetKind.Animation ? ref motion : ref sound);
            if (c.Start + 1e-9 < end) throw new InvalidDataException("Clips of the same kind cannot overlap on one node.");
            end = c.End;
            last = c.Start;
        }
        return at;
    }

    internal bool Controls(AssetKind kind) => Enabled && Director is { ActiveInHierarchy: true } node &&
        node.Get<Timeline>() is { Enabled: true } && Array.IndexOf(MediaKinds, kind) >= 0;

    private (int Sound, int Motion) ActiveClips(double time)
    {
        if (ClipCount <= 8)
        {
            int sound = -1, motion = -1;
            for (int i = 0; i < ClipCount && ClipStarts[i] <= time; i++)
            {
                if (time >= ClipStarts[i] + ClipLengths[i]) continue;
                if (MediaKinds[i] == AssetKind.Audio) sound = i;
                else motion = i;
            }
            return (sound, motion);
        }

        // Same-kind clips never overlap. A single upper bound gives the latest
        // start, and its link finds the other lane even across a long run of clips.
        if (!_indexed)
        {
            if (_previousOther.Length < ClipCount) _previousOther = new short[ClipCount];
            short sound = -1, motion = -1;
            for (short i = 0; i < ClipCount; ++i)
            {
                if (MediaKinds[i] == AssetKind.Audio) { _previousOther[i] = motion; sound = i; }
                else { _previousOther[i] = sound; motion = i; }
            }
            _indexed = true;
        }
        int low = 0, high = ClipCount;
        while (low < high)
        {
            int mid = (low + high) >> 1;
            if (ClipStarts[mid] <= time) low = mid + 1;
            else high = mid;
        }
        if (low == 0) return (-1, -1);
        int last = low - 1, other = _previousOther[last];
        return MediaKinds[last] == AssetKind.Audio ? (Active(last), Active(other)) : (Active(other), Active(last));

        int Active(int i) => i >= 0 && time < ClipStarts[i] + ClipLengths[i] ? i : -1;
    }

    internal void SampleMedia(double time, float speed, bool seek)
    {
        var (sound, motion) = ActiveClips(time);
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
