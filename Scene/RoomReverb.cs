namespace Toy3D.Scenes;

/// <summary>Four damped, decorrelated delay lines coupled by a normalized Hadamard matrix at 48 kHz.</summary>
internal sealed class RoomReverb
{
    private sealed class Delay(int length)
    {
        private readonly float[] _buffer = new float[length];
        private float _previous;
        private int _index;

        public int Bytes => _buffer.Length * sizeof(float);
        public float Read() => _previous += 0.58f * (_buffer[_index] - _previous);

        public void Reset()
        {
            Array.Clear(_buffer);
            _previous = 0;
            _index = 0;
        }

        public void Write(float input, float feedback)
        {
            _buffer[_index] = input + feedback * 0.38f;
            if (++_index == _buffer.Length) _index = 0;
        }
    }

    private readonly Delay _a = new(1423), _b = new(1669), _c = new(1871), _d = new(2137);
    private int _tail;
    public bool Active => _tail > 0;
    public int BufferedBytes => _a.Bytes + _b.Bytes + _c.Bytes + _d.Bytes;

    public void Mix(ReadOnlySpan<float> send, Span<float> samples, int stride)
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
            int offset = stride * i;
            samples[offset] += (a + c) * 0.22f;
            samples[offset + 1] += (b - d) * 0.22f;
            if (stride > 2)
            {
                samples[offset + 4] += (b + d) * 0.15f;
                samples[offset + 5] += (a - c) * 0.15f;
            }
            if (stride >= 8)
            {
                samples[offset + 6] += (a - b) * 0.12f;
                samples[offset + 7] += (c + d) * 0.12f;
            }
            if (stride == 12)
            {
                samples[offset + 8] += (a + d) * 0.08f;
                samples[offset + 9] += (b - c) * 0.08f;
                samples[offset + 10] += (a - d) * 0.08f;
                samples[offset + 11] += (b + c) * 0.08f;
            }
            if (--_tail == 0)
            {
                // The next send may start in this block, long after this room went silent.
                _a.Reset();
                _b.Reset();
                _c.Reset();
                _d.Reset();
            }
        }
    }
}
