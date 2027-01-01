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
        if (ChannelKeys.Length != ChannelCurves.Length || ChannelKeys.Length > _times.Length * (int)TimelineChannel.Blue)
            throw new InvalidDataException("Mismatched timeline channel controls.");
        int last = -1;
        for (int i = 0; i < ChannelKeys.Length; ++i)
        {
            int code = ChannelKeys[i];
            if (code <= last || code / Stride >= _times.Length || code % Stride is < 1 or > (int)TimelineChannel.Blue ||
                !ValidHandles(ChannelCurves[i]))
                throw new InvalidDataException("Invalid timeline channel or control point.");
            last = code;
        }
    }

    // Channel zero is never stored, so the complement is always an insertion point.
    private int FirstChannel(int row) => ~Array.BinarySearch(ChannelKeys, row * Stride);

    private void ShiftChannels(int row, bool insert)
    {
        if (ChannelKeys.Length == 0) return;
        int first = FirstChannel(row);
        if (!insert)
        {
            int after = FirstChannel(row + 1);
            if (after != first)
            {
                ChannelKeys = [.. ChannelKeys.AsSpan(0, first), .. ChannelKeys.AsSpan(after)];
                ChannelCurves = [.. ChannelCurves.AsSpan(0, first), .. ChannelCurves.AsSpan(after)];
            }
        }
        int delta = insert ? Stride : -Stride;
        for (int i = first; i < ChannelKeys.Length; i++) ChannelKeys[i] += delta;
    }

    private void MoveChannels(int from, int to)
    {
        if (ChannelKeys.Length == 0) return;
        int first = FirstChannel(from), after = FirstChannel(from + 1);
        int count = after - first;
        // A row has at most one override for each of the twelve scalar/rotation channels.
        Span<int> codes = stackalloc int[(int)TimelineChannel.Blue];
        Span<Vector4> values = stackalloc Vector4[(int)TimelineChannel.Blue];
        ChannelKeys.AsSpan(first, count).CopyTo(codes);
        ChannelCurves.AsSpan(first, count).CopyTo(values);
        int start = from < to ? after : FirstChannel(to);
        int end = from < to ? FirstChannel(to + 1) : first;
        int shifted = from < to ? first : start + count;
        int delta = from < to ? -Stride : Stride;
        int length = end - start;
        Array.Copy(ChannelKeys, start, ChannelKeys, shifted, length);
        Array.Copy(ChannelCurves, start, ChannelCurves, shifted, length);
        for (int i = shifted; i < shifted + length; i++) ChannelKeys[i] += delta;
        int destination = from < to ? end - count : start;
        for (int i = 0; i < count; i++)
        {
            ChannelKeys[destination + i] = codes[i] + (to - from) * Stride;
            ChannelCurves[destination + i] = values[i];
        }
    }

    /// <summary>Read an explicit override. Null means the channel inherits the segment, then the track.</summary>
    public Vector4? EasingAt(int segment, TimelineChannel channel)
    {
        if (channel == TimelineChannel.All) return EasingAt(segment);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)segment, (uint)Math.Max(0, _times.Length - 1));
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
        double fraction = (time - _times[i]) / (_times[j] - _times[i]);
        result.Fill(Progress(i, fraction));
        if (ChannelKeys.Length == 0) return;
        int first = FirstChannel(i);
        for (int k = first; k < ChannelKeys.Length && ChannelKeys[k] / Stride == i; ++k)
            result[ChannelKeys[k] % Stride] = Interpolate(fraction, ChannelCurves[k]);
    }

    public float ValueAt(int key, TimelineChannel channel)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)key, (uint)_times.Length);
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
        ValidateKey(edited, key, CheckTimes());
        Positions[key] = position;
        Scales[key] = scale;
        LensAndPower[key] = lens;
        Colors[key] = color;
    }
}
