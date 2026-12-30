using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

// Stable channel IDs are part of the serialized clip. Rotation uses one shortest-arc quaternion path.
public enum TimelineChannel
{
    All = 0, PositionX = 1, PositionY = 2, PositionZ = 3, Rotation = 4,
    ScaleX = 5, ScaleY = 6, ScaleZ = 7, FieldOfView = 8, Intensity = 9, Red = 10, Green = 11, Blue = 12,
}

public sealed partial class TimelineTrack
{
    // Only overrides occupy storage. Sorting by left key then channel permits one lookup per sample.
    private const int Stride = 16;
    [EngineProperty(Hidden = true)] private int[] ChannelKeys { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector4[] ChannelCurves { get; set; } = [];
    public int OverrideCount => ChannelKeys.Length;

    private void ValidateChannels()
    {
        if (ChannelKeys.Length != ChannelCurves.Length || ChannelKeys.Length > Times.Length * (int)TimelineChannel.Blue)
            throw new InvalidDataException("Mismatched timeline channel controls.");
        int last = -1;
        for (int i = 0; i < ChannelKeys.Length; ++i)
        {
            int code = ChannelKeys[i];
            if (code <= last || code / Stride >= Times.Length || code % Stride is < 1 or > (int)TimelineChannel.Blue ||
                !ValidHandles(ChannelCurves[i]))
                throw new InvalidDataException("Invalid timeline channel or control point.");
            last = code;
        }
    }

    private void ReorderChannels(List<Key> keys)
    {
        if (ChannelKeys.Length == 0) return;
        var map = new int[Times.Length];
        Array.Fill(map, -1);
        for (int i = 0; i < keys.Count; i++)
            if (keys[i].Source >= 0) map[keys[i].Source] = i;
        int used = 0;
        for (int j = 0; j < ChannelKeys.Length; j++)
        {
            int code = ChannelKeys[j];
            int row = map[code / Stride];
            if (row < 0) continue;
            ChannelKeys[used] = row * Stride + code % Stride;
            ChannelCurves[used++] = ChannelCurves[j];
        }
        if (used < ChannelKeys.Length)
        {
            ChannelKeys = ChannelKeys[..used];
            ChannelCurves = ChannelCurves[..used];
        }
        Array.Sort(ChannelKeys, ChannelCurves);
    }

    /// <summary>Read an explicit override. Null means the channel inherits the segment, then the track.</summary>
    public Vector4? EasingAt(int segment, TimelineChannel channel)
    {
        if (channel == TimelineChannel.All) return EasingAt(segment);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)segment, (uint)Math.Max(0, Times.Length - 1));
        if (channel is < TimelineChannel.PositionX or > TimelineChannel.Blue)
            throw new ArgumentOutOfRangeException(nameof(channel));
        int i = Array.BinarySearch(ChannelKeys, segment * Stride + (int)channel);
        return i < 0 ? null : ChannelCurves[i];
    }

    public void SetEasing(int segment, TimelineChannel channel, Vector4? handles)
    {
        if (channel == TimelineChannel.All) { SetEasing(segment, handles); return; }
        if (EasingAt(segment, channel) == handles) return;
        if (handles is { } p && !ValidHandles(p)) throw new ArgumentOutOfRangeException(nameof(handles));
        int code = segment * Stride + (int)channel;
        int i = Array.BinarySearch(ChannelKeys, code);
        if (i < 0)
        {
            i = ~i;
            ChannelKeys = [.. ChannelKeys.AsSpan(0, i), code, .. ChannelKeys.AsSpan(i)];
            ChannelCurves = [.. ChannelCurves.AsSpan(0, i), handles!.Value, .. ChannelCurves.AsSpan(i)];
        }
        else if (handles is { } value) ChannelCurves[i] = value;
        else
        {
            ChannelKeys = [.. ChannelKeys.AsSpan(0, i), .. ChannelKeys.AsSpan(i + 1)];
            ChannelCurves = [.. ChannelCurves.AsSpan(0, i), .. ChannelCurves.AsSpan(i + 1)];
        }
    }

    public float Progress(int segment, double fraction, TimelineChannel channel)
    {
        if (!double.IsFinite(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
        return Interpolate(fraction, EasingAt(segment, channel) ?? EasingAt(segment));
    }

    private void SampleChannels(int i, int j, double time, Span<float> result)
    {
        if (i == j) { result.Clear(); return; }
        double fraction = (time - Times[i]) / (Times[j] - Times[i]);
        result.Fill(Progress(i, fraction));
        if (ChannelKeys.Length == 0) return;
        int first = ~Array.BinarySearch(ChannelKeys, i * Stride);
        for (int k = first; k < ChannelKeys.Length && ChannelKeys[k] / Stride == i; ++k)
            result[ChannelKeys[k] % Stride] = Interpolate(fraction, ChannelCurves[k]);
    }

    public float ValueAt(int key, TimelineChannel channel)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)key, (uint)Times.Length);
        return channel switch
        {
            >= TimelineChannel.PositionX and <= TimelineChannel.PositionZ => Positions[key][channel - TimelineChannel.PositionX],
            >= TimelineChannel.ScaleX and <= TimelineChannel.ScaleZ => Scales[key][channel - TimelineChannel.ScaleX],
            >= TimelineChannel.FieldOfView and <= TimelineChannel.Intensity => LensAndPower[key][channel - TimelineChannel.FieldOfView],
            >= TimelineChannel.Red and <= TimelineChannel.Blue => Colors[key][channel - TimelineChannel.Red],
            _ => throw new ArgumentOutOfRangeException(nameof(channel), "Select a scalar channel."),
        };
    }

    /// <summary>Edit one key value without recapturing the other properties on the live object.</summary>
    public void SetValue(int key, TimelineChannel channel, float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (ValueAt(key, channel) == value) return;
        var current = Read(key);
        var pose = current.Pose;
        var position = pose.Position;
        var scale = pose.Scale;
        var lens = current.LensAndPower;
        var color = current.Color;
        if (channel <= TimelineChannel.PositionZ) position[channel - TimelineChannel.PositionX] = value;
        else if (channel <= TimelineChannel.ScaleZ) scale[channel - TimelineChannel.ScaleX] = value;
        else if (channel <= TimelineChannel.Intensity) lens[channel - TimelineChannel.FieldOfView] = value;
        else color[channel - TimelineChannel.Red] = value;
        var edited = current with { Pose = new(position, pose.Rotation, scale), LensAndPower = lens, Color = color };
        ValidateKeys(Times.Length, i => i == key ? edited : Read(i));
        Positions[key] = position;
        Scales[key] = scale;
        LensAndPower[key] = lens;
        Colors[key] = color;
    }
}
