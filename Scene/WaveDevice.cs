using System.Runtime.InteropServices;

namespace Toy3D.Scenes;

/// <summary>Windows stereo output. Only recycle headers after the driver returns WHDR_DONE.</summary>
internal sealed class WaveDevice : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Alignment, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public int Bytes, Recorded;
        public nuint User;
        public int Flags, Loops;
        public nint Next, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Caps
    {
        public ushort Manufacturer, Product;
        public uint Driver;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Formats;
        public ushort Channels, Reserved;
        public uint Support;
    }

    private const string Library = "winmm.dll";
    [DllImport(Library)] private static extern uint waveOutGetNumDevs();
    [DllImport(Library, ExactSpelling = true)] private static extern uint waveOutGetDevCapsW(nuint index, out Caps caps, uint size);
    [DllImport(Library)] private static extern uint waveOutOpen(out nint device, uint id, in WaveFormat format,
        nint callback, nint instance, uint flags);
    [DllImport(Library)] private static extern uint waveOutPrepareHeader(nint device, nint header, int size);
    [DllImport(Library)] private static extern uint waveOutUnprepareHeader(nint device, nint header, int size);
    [DllImport(Library)] private static extern uint waveOutWrite(nint device, nint header, int size);
    [DllImport(Library)] private static extern uint waveOutPause(nint device);
    [DllImport(Library)] private static extern uint waveOutRestart(nint device);
    [DllImport(Library)] private static extern uint waveOutReset(nint device);
    [DllImport(Library)] private static extern uint waveOutClose(nint device);

    private static readonly int HeaderSize = Marshal.SizeOf<Header>();
    private static readonly int FlagsOffset = (int)Marshal.OffsetOf<Header>(nameof(Header.Flags));
    private readonly float[] _mix = new float[2048];
    private readonly short[] _pcm = new short[2048];
    private readonly nint[] _headers = new nint[4];
    private nint _device;
    private int _next, _prepared;

    public static Dictionary<string, uint> Outputs()
    {
        var result = new Dictionary<string, uint>(StringComparer.Ordinal);
        if (!OperatingSystem.IsWindows()) return result;
        uint devices = waveOutGetNumDevs();
        uint size = (uint)Marshal.SizeOf<Caps>();
        for (uint i = 0; i < devices; i++)
        {
            if (waveOutGetDevCapsW(i, out var caps, size) != 0 || string.IsNullOrWhiteSpace(caps.Name) ||
                caps.Name.Any(char.IsControl)) continue;
            string name = caps.Name;
            for (int duplicate = 2; !result.TryAdd(name, i); duplicate++) name = $"{caps.Name} ({duplicate})";
        }
        return result;
    }

    public string Output { get; } = "";

    public WaveDevice(string preferred)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Windows audio output unavailable.");
        WaveFormat format = new() { Tag = 1, Channels = 2, Bits = 16, Alignment = 4,
            Rate = AudioMixer.SampleRate, BytesPerSecond = AudioMixer.SampleRate * 4 };
        if (preferred.Length != 0 && Outputs().TryGetValue(preferred, out uint index) &&
            waveOutOpen(out _device, index, format, 0, 0, 0) == 0) Output = preferred;
        else Check(waveOutOpen(out _device, uint.MaxValue, format, 0, 0, 0));
        try
        {
            for (int i = 0; i < _headers.Length; i++)
            {
                int bytes = _pcm.Length * sizeof(short);
                nint header = _headers[i] = Marshal.AllocHGlobal(HeaderSize + bytes);
                Marshal.StructureToPtr(new Header { Data = header + HeaderSize, Bytes = bytes }, header, false);
                Check(waveOutPrepareHeader(_device, header, HeaderSize));
                _prepared++;
            }
        }
        catch { Dispose(); throw; }
    }

    public void Fill(AudioMixer mixer)
    {
        for (int i = 0; i < _headers.Length; i++)
        {
            nint header = _headers[_next];
            if ((Marshal.ReadInt32(header, FlagsOffset) & 0x10) != 0) break; // WHDR_INQUEUE
            mixer.MixRealtime(_mix);
            for (int j = 0; j < _mix.Length; j++) _pcm[j] = (short)(_mix[j] * short.MaxValue);
            Marshal.Copy(_pcm, 0, header + HeaderSize, _pcm.Length);
            Check(waveOutWrite(_device, header, HeaderSize));
            _next = (_next + 1) % _headers.Length;
        }
    }

    public void Pause(bool paused) => Check(paused ? waveOutPause(_device) : waveOutRestart(_device));

    private static void Check(uint result)
    {
        if (result != 0) throw new IOException($"Windows audio driver returned {result}.");
    }

    public void Dispose()
    {
        if (_device == 0) return;
        waveOutReset(_device);
        for (int i = 0; i < _headers.Length; i++)
        {
            if (_headers[i] == 0) continue;
            if (i >= _prepared || waveOutUnprepareHeader(_device, _headers[i], HeaderSize) == 0)
                Marshal.FreeHGlobal(_headers[i]);
        }
        waveOutClose(_device);
        _device = 0;
    }
}
