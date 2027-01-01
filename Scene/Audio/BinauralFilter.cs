using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Toy3D.Scenes.Kemar;

namespace Toy3D.Scenes;

/// <summary>Per-voice stereo FIR. A duplicated circular history makes every SIMD load contiguous.</summary>
internal sealed class BinauralFilter
{
    private const int FadeFrames = 128;
    private readonly float[] _history = new float[2 * Taps];
    private readonly float[] _current = new float[2 * Taps];
    private readonly float[] _target = new float[2 * Taps];
    public int BufferedBytes => (_history.Length + _current.Length + _target.Length) * sizeof(float);
    private int _head, _fade, _tail;
    private float _azimuth = float.NaN, _elevation;

    public void Reset()
    {
        Array.Clear(_history);
        _azimuth = float.NaN;
        _head = _fade = _tail = 0;
    }

    public void Aim(Kemar table, float azimuth, float elevation)
    {
        if (_azimuth == azimuth && _elevation == elevation) return;
        if (float.IsNaN(_azimuth)) table.Sample(azimuth, elevation, _current);
        else
        {
            // Continue from the current coefficients even if the direction changes again partway through a fade.
            table.Sample(azimuth, elevation, _target);
            _fade = FadeFrames;
        }
        _azimuth = azimuth;
        _elevation = elevation;
    }

    public void MixRun(ReadOnlySpan<float> input, int channels, in MixParameters state, ref float filter,
        float gain, Span<float> stereo, Span<float> send)
    {
        _tail = Taps - 1;
        float coefficient = state.Occluded ? .12f : 1;
        for (int i = 0; i < stereo.Length;)
        {
            if (_fade != 0 || _head is > 0 and < 4 || stereo.Length - i < 8)
            {
                Filter(input, channels, i / 2, state, coefficient, ref filter, send);
                Convolve(filter * gain, ref stereo[i], ref stereo[i + 1]);
                i += 2;
                continue;
            }

            if (_head == 0) _head = Taps;
            for (int n = 0; n < 4; n++)
            {
                Filter(input, channels, i / 2 + n, state, coefficient, ref filter, send);
                _history[--_head] = filter * gain;
            }
            MixFour(stereo.Slice(i, 8));
            i += 8;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter(ReadOnlySpan<float> input, int channels, int frame, in MixParameters state,
        float coefficient, ref float filter, Span<float> send)
    {
        float mono = channels == 1 ? input[frame] : (input[2 * frame] + input[2 * frame + 1]) * .5f;
        filter += (mono - filter) * coefficient;
        // The room receives panned samples before the stereo ear response.
        if (!send.IsEmpty) send[frame] += (filter * state.Left + filter * state.Right) * .5f * state.ReverbSend;
    }

    // Four adjacent windows reuse the same coefficients. Keep the per-sample reduction order
    // and delay mirroring until all four windows have consumed the oldest samples.
    private void MixFour(Span<float> stereo)
    {
        var current = MemoryMarshal.Cast<float, Vector<float>>(_current.AsSpan());
        var h0 = MemoryMarshal.Cast<float, Vector<float>>(_history.AsSpan(_head + 3, Taps));
        var h1 = MemoryMarshal.Cast<float, Vector<float>>(_history.AsSpan(_head + 2, Taps));
        var h2 = MemoryMarshal.Cast<float, Vector<float>>(_history.AsSpan(_head + 1, Taps));
        var h3 = MemoryMarshal.Cast<float, Vector<float>>(_history.AsSpan(_head, Taps));
        Vector<float> a0 = default, b0 = default, a1 = default, b1 = default;
        Vector<float> a2 = default, b2 = default, a3 = default, b3 = default;
        for (int i = 0; i < h0.Length; i++)
        {
            var l = current[i];
            var r = current[i + h0.Length];
            a0 = Vector.MultiplyAddEstimate(h0[i], l, a0);
            b0 = Vector.MultiplyAddEstimate(h0[i], r, b0);
            a1 = Vector.MultiplyAddEstimate(h1[i], l, a1);
            b1 = Vector.MultiplyAddEstimate(h1[i], r, b1);
            a2 = Vector.MultiplyAddEstimate(h2[i], l, a2);
            b2 = Vector.MultiplyAddEstimate(h2[i], r, b2);
            a3 = Vector.MultiplyAddEstimate(h3[i], l, a3);
            b3 = Vector.MultiplyAddEstimate(h3[i], r, b3);
        }
        stereo[0] += Vector.Sum(a0);
        stereo[1] += Vector.Sum(b0);
        stereo[2] += Vector.Sum(a1);
        stereo[3] += Vector.Sum(b1);
        stereo[4] += Vector.Sum(a2);
        stereo[5] += Vector.Sum(b2);
        stereo[6] += Vector.Sum(a3);
        stereo[7] += Vector.Sum(b3);
        _history.AsSpan(_head, 4).CopyTo(_history.AsSpan(_head + Taps));
    }

    public void Mix(float value, ref float left, ref float right)
    {
        _tail = Taps - 1;
        Convolve(value, ref left, ref right);
    }

    // No further input is required to reproduce the contribution of preceding frames.
    public bool Drain(Span<float> stereo)
    {
        for (int i = 0; i < stereo.Length && _tail > 0; i += 2)
        {
            Convolve(0, ref stereo[i], ref stereo[i + 1]);
            _tail--;
        }
        return _tail == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Convolve(float value, ref float left, ref float right)
    {
        if (_head == 0) _head = Taps;
        _head--;
        _history[_head] = _history[_head + Taps] = value;
        var current = MemoryMarshal.Cast<float, Vector<float>>(_current.AsSpan());
        if (_fade != 0)
        {
            var target = MemoryMarshal.Cast<float, Vector<float>>(_target.AsSpan());
            float rate = 1f / _fade--;
            for (int i = 0; i < current.Length; i++)
                current[i] += (target[i] - current[i]) * rate;
        }
        var history = MemoryMarshal.Cast<float, Vector<float>>(_history.AsSpan(_head, Taps));
        var a = Vector<float>.Zero;
        var b = Vector<float>.Zero;
        for (int i = 0; i < history.Length; i++)
        {
            a = Vector.MultiplyAddEstimate(history[i], current[i], a);
            b = Vector.MultiplyAddEstimate(history[i], current[i + history.Length], b);
        }
        left += Vector.Sum(a);
        right += Vector.Sum(b);
    }
}
