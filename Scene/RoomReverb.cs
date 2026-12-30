namespace Toy3D.Scenes;

/// <summary>Four damped, decorrelated delay lines coupled by a normalized Hadamard matrix at 48 kHz.</summary>
internal sealed class RoomReverb
{
    private sealed class Delay(int length)
    {
        private readonly float[] _buffer = new float[length];
        private float _previous;
        private int _index;

        public float Read() => _previous += 0.58f * (_buffer[_index] - _previous);

        public void Write(float input, float feedback)
        {
            _buffer[_index] = input + feedback * 0.38f;
            if (++_index == _buffer.Length) _index = 0;
        }
    }

    private readonly Delay _a = new(1423), _b = new(1669), _c = new(1871), _d = new(2137);
    private int _tail;
    public bool Active => _tail > 0;

    public void Mix(ReadOnlySpan<float> send, Span<float> stereo)
    {
        for (int i = 0; i < send.Length; i++)
        {
            float x = send[i];
            if (x != 0) _tail = 2 * AudioMixer.SampleRate;
            if (_tail == 0) continue;
            float a = _a.Read(), b = _b.Read(), c = _c.Read(), d = _d.Read();
            _a.Write(x, a + b + c + d);
            _b.Write(x, a - b + c - d);
            _c.Write(x, a + b - c - d);
            _d.Write(-x, a - b - c + d);
            stereo[2 * i] += (a + c) * 0.22f;
            stereo[2 * i + 1] += (b - d) * 0.22f;
            _tail--;
        }
    }
}
