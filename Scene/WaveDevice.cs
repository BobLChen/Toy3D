using System.Runtime.InteropServices;

namespace Toy3D.Scenes;

/// <summary>Windows interleaved PCM output. Only recycle headers after the driver returns WHDR_DONE.</summary>
internal sealed class WaveDevice : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Alignment, Bits, Extra;
        // WAVEFORMATEXTENSIBLE suffix. Stereo uses legacy PCM with cbSize = 0.
        public ushort ValidBits;
        public uint ChannelMask;
        public Guid SubFormat;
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
    private readonly float[] _mix;
    private readonly short[] _pcm;
    private readonly nint[] _headers = new nint[4];
    private const uint CallbackEvent = 0x00050000;
    private readonly AutoResetEvent _ready;
    private readonly Lock _submit = new();
    private Thread? _thread;
    private volatile bool _closing;
    private bool _paused;
    private nint _device;
    public volatile Exception? Failure;
    public int ThreadId => _thread?.ManagedThreadId ?? 0;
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

    public SpeakerLayout Layout { get; }

    public WaveDevice(string preferred, SpeakerLayout layout, AudioMixer mixer, bool paused)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Windows audio output unavailable.");
        _ready = new(false);
        try
        {
            // Keep the event alive until waveOutClose. Completion signals may coalesce.
            nint signal = _ready.SafeWaitHandle.DangerousGetHandle();
            if (preferred.Length != 0 && Outputs().TryGetValue(preferred, out uint index) &&
                Open(index, layout, signal, out var selected) == 0) Output = preferred;
            else Check(Open(uint.MaxValue, layout, signal, out selected));
            Layout = selected;
            _mix = new float[1024 * (int)Layout];
            _pcm = new short[_mix.Length];
            for (int i = 0; i < _headers.Length; i++)
            {
                int bytes = _pcm.Length * sizeof(short);
                nint header = _headers[i] = Marshal.AllocHGlobal(HeaderSize + bytes);
                Marshal.StructureToPtr(new Header { Data = header + HeaderSize, Bytes = bytes }, header, false);
                Check(waveOutPrepareHeader(_device, header, HeaderSize));
                _prepared++;
            }
            _paused = paused;
            var thread = new Thread(() => Run(mixer)) { IsBackground = true, Name = "Toy3D Audio" };
            thread.Start();
            _thread = thread;
        }
        catch { Dispose(); throw; }
    }

    private static readonly SpeakerLayout[] Formats =
        [SpeakerLayout.Surround714, SpeakerLayout.Surround71, SpeakerLayout.Surround51, SpeakerLayout.Stereo];

    internal static ReadOnlySpan<SpeakerLayout> Candidates(SpeakerLayout requested) =>
        Formats.AsSpan(Array.IndexOf(Formats, requested));

    private uint Open(uint index, SpeakerLayout layout, nint signal, out SpeakerLayout selected)
    {
        uint status = 1;
        selected = layout;
        foreach (var candidate in Candidates(layout))
        {
            selected = candidate;
            bool surround = selected != SpeakerLayout.Stereo;
            ushort frame = (ushort)((int)selected * sizeof(short));
            WaveFormat format = new()
            {
                Tag = (ushort)(surround ? 0xFFFE : 1), Channels = (ushort)selected, Bits = 16,
                Alignment = frame, Rate = AudioMixer.SampleRate, BytesPerSecond = (uint)(AudioMixer.SampleRate * frame),
                Extra = (ushort)(surround ? 22 : 0), ValidBits = 16,
                ChannelMask = selected switch
                {
                    SpeakerLayout.Surround714 => Assets.AudioClip.Surround714Mask,
                    SpeakerLayout.Surround71 => 0x63F, SpeakerLayout.Surround51 => 0x60F, _ => 3,
                },
                SubFormat = new("00000001-0000-0010-8000-00aa00389b71"),
            };
            status = waveOutOpen(out var handle, index, format, signal, 0, CallbackEvent);
            if (status == 0) { _device = handle; return 0; }
        }
        return status;
    }

    public void Wake() => _ready.Set();

    private void Run(AudioMixer mixer)
    {
        try
        {
            while (!_closing)
            {
                _ready.WaitOne();
                lock (_submit)
                    if (!_closing && !_paused) Fill(mixer);
            }
        }
        catch (Exception error) { Failure = error; }
    }

    private void Fill(AudioMixer mixer)
    {
        for (int i = 0; i < _headers.Length; i++)
        {
            nint header = _headers[_next];
            if ((Marshal.ReadInt32(header, FlagsOffset) & 0x10) != 0) break; // WHDR_INQUEUE
            if (!mixer.MixOutput(_mix, Layout)) break;
            for (int j = 0; j < _mix.Length; j++) _pcm[j] = (short)(_mix[j] * short.MaxValue);
            Marshal.Copy(_pcm, 0, header + HeaderSize, _pcm.Length);
            Check(waveOutWrite(_device, header, HeaderSize));
            _next = (_next + 1) % _headers.Length;
        }
    }

    public void Pause(bool paused)
    {
        lock (_submit)
        {
            if (paused == _paused) return;
            Check(paused ? waveOutPause(_device) : waveOutRestart(_device));
            _paused = paused;
            if (!paused) Wake();
        }
    }

    private static void Check(uint result)
    {
        if (result != 0) throw new IOException($"Windows audio driver returned {result}.");
    }

    public void Dispose()
    {
        if (_closing) return;
        _closing = true;
        Wake();
        _thread?.Join();
        _thread = null;
        if (_device == 0) { _ready.Dispose(); return; }
        waveOutReset(_device);
        for (int i = 0; i < _headers.Length; i++)
        {
            if (_headers[i] == 0) continue;
            if (i >= _prepared || waveOutUnprepareHeader(_device, _headers[i], HeaderSize) == 0)
                Marshal.FreeHGlobal(_headers[i]);
        }
        waveOutClose(_device);
        _ready.Dispose();
        _device = 0;
    }
}
