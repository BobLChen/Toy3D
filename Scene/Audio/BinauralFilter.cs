using System.Numerics;
using System.Runtime.CompilerServices;
using static Toy3D.Scenes.Kemar;

namespace Toy3D.Scenes;

/// <summary>Per-voice stereo FIR. A duplicated circular history makes every SIMD load contiguous.</summary>
internal sealed class BinauralFilter
{
    private const int FadeFrames = 128;
    private readonly float[] _history = new float[2 * Taps];
    private readonly float[] _current = new float[2 * Taps];
    private readonly float[] _target = new float[2 * Taps];
    private int _head, _fade;
    private float _azimuth = float.NaN, _elevation;
    public int Tail { get; set; }

    public void Reset()
    {
        Array.Clear(_history);
        _azimuth = float.NaN;
        _head = _fade = Tail = 0;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Mix(float value, ref float left, ref float right)
    {
        if (_head == 0) _head = Taps;
        _head--;
        _history[_head] = _history[_head + Taps] = value;
        if (_fade != 0)
        {
            float rate = 1f / _fade--;
            for (int i = 0; i < _current.Length; i += Vector<float>.Count)
            {
                var from = new Vector<float>(_current, i);
                var to = new Vector<float>(_target, i);
                (from + (to - from) * rate).CopyTo(_current, i);
            }
        }
        var a = Vector<float>.Zero;
        var b = Vector<float>.Zero;
        for (int i = 0; i < Taps; i += Vector<float>.Count)
        {
            var x = new Vector<float>(_history, _head + i);
            a = Vector.MultiplyAddEstimate(x, new Vector<float>(_current, i), a);
            b = Vector.MultiplyAddEstimate(x, new Vector<float>(_current, i + Taps), b);
        }
        left += Vector.Sum(a);
        right += Vector.Sum(b);
    }
}
