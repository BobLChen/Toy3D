using System.Numerics;
using System.Text.Json;

namespace Toy3D.Assets;

public sealed record AnimationCue(double Time, string Name);

public sealed partial record ModelAnimation
{
    public AnimationCue[] Events { get; init; } = [];
    public double Duration => End - Start;

    public static ModelAnimation Parse(byte[] bytes)
    {
        var clip = JsonSerializer.Deserialize<ModelAnimation>(bytes, new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true });
        if (clip == null) throw new InvalidDataException("Empty animation.");
        clip.Validate();
        return clip;
    }

    internal long Validate()
    {
        if (Tracks == null || Events == null || !double.IsFinite(Duration) || Duration < 0 || Events.Length > 4096 ||
            Tracks.Length > 1_000_000) throw new InvalidDataException("Invalid animation.");
        long size = 128;
        foreach (var track in Tracks)
        {
            if (track == null || track.Keys == null || track.Element < 0 || !Enum.IsDefined(track.Type))
                throw new InvalidDataException("Invalid animation track.");
            double previous = double.NegativeInfinity;
            foreach (var key in track.Keys)
            {
                if (!double.IsFinite(key.Time) || key.Time < previous || !float.IsFinite(key.Value.LengthSquared()) ||
                    track.Type == TrackType.Rotation && key.Value.LengthSquared() < 1e-12f)
                    throw new InvalidDataException("Invalid keyframe.");
                previous = key.Time;
            }
            size += 64 + track.Keys.Length * 32L + (track.Property?.Length ?? 0) * 2L;
        }
        foreach (var cue in Events)
        {
            if (cue == null || string.IsNullOrWhiteSpace(cue.Name) || !(cue.Time >= Start && cue.Time <= End))
                throw new InvalidDataException("Invalid animation event.");
            size += 48 + cue.Name.Length * 2L;
        }
        return size;
    }

    public static Vector4 Sample(ModelTrack track, double time)
    {
        var keys = track.Keys;
        if (keys.Length == 0 || !double.IsFinite(time)) throw new ArgumentException("Missing key or invalid time.");
        int low = 0, high = keys.Length;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (keys[mid].Time <= time) low = mid + 1;
            else high = mid;
        }
        if (low == 0) return keys[0].Value;
        var a = keys[low - 1];
        if (low == keys.Length || (a.Flags & 1) != 0) return a.Value;
        var b = keys[low];
        float weight = (float)((time - a.Time) / (b.Time - a.Time));
        if (track.Type != TrackType.Rotation) return Vector4.Lerp(a.Value, b.Value, weight);
        static Quaternion Rotation(Vector4 v) => Quaternion.Normalize(new(v.X, v.Y, v.Z, v.W));
        var q = Quaternion.Slerp(Rotation(a.Value), Rotation(b.Value), weight);
        return new(q.X, q.Y, q.Z, q.W);
    }
}

public sealed partial class AssetManager
{
    public AssetLease<ModelAnimation> AcquireAnimation(Guid id)
    {
        var record = Require(id, AssetKind.Animation);
        static (ModelAnimation, long) Size(ModelAnimation clip) => (clip, clip.Validate());
        return record.Storage == AssetStorage.Legacy
            ? Acquire(id, bytes => Size(ModelAnimation.Parse(bytes)))
            : AcquireFields(id, AssetKind.Animation, f => Size(ModelAnimation.Load(f)));
    }
}
