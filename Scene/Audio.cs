using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum AudioBus { Effects, Music, Dialogue, Ambience }

[EngineType("AudioListener")]
public sealed class AudioListener : ScriptComponent
{
    public override void Start() => Node.Scene.Audio.Listener = this;
    public override void Stop()
    {
        if (Node.Scene.Audio.Listener == this) Node.Scene.Audio.Listener = null;
    }
}

[EngineType("AudioSource")]
public sealed class AudioSource : ScriptComponent
{
    [EngineProperty] public Guid Sound { get; set; }
    [EngineProperty] public AudioBus Bus { get; set; }
    [EngineProperty] public bool PlayOnStart { get; set; } = true;
    [EngineProperty] public bool Loop { get; set; }
    [EngineProperty] public bool Streaming { get; set; }
    [EngineProperty(Minimum = 0)] public float NoiseRadius { get; set; }
    [EngineProperty] public int OcclusionLayers { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float ReverbSend { get; set; }
    [EngineProperty] public bool Spatial { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float Volume { get; set; } = 1;
    [EngineProperty(Minimum = 0.1, Maximum = 4, Step = 0.05)] public float Pitch { get; set; } = 1;
    [EngineProperty(Minimum = 0.01)] public float MinDistance { get; set; } = 1;
    [EngineProperty(Minimum = 0.01)] public float MaxDistance { get; set; } = 35;
    public bool Paused { get; set; }
    public bool Playing => Lease != null || Stream != null;
    public bool Occluded { get; internal set; }
    public long StarvedFrames => Interlocked.Read(ref Starved);
    internal long Starved;
    internal MixParameters Parameters;
    internal volatile bool Completed;
    internal string? PlaybackError;
    public int BufferedBytes => Stream?.BufferedBytes ?? Lease?.Value.Samples.Length * sizeof(float) ?? 0;
    public double Duration => Lease?.Value.Duration ?? (Stream != null ? (double)Stream.Frames / Stream.SampleRate : 0);
    public double Time => Playing ? Volatile.Read(ref Cursor) / (Stream?.SampleRate ?? Lease!.Value.SampleRate) : 0;
    internal float LowPass;
    internal AudioStream? Stream;
    internal AssetLease<AudioClip>? Lease;
    internal double Cursor;
    internal TimelineTrack? TimelineOwner;
    internal float TimelineRate;
    internal int SectionEnd;

    public override void Start()
    {
        if (PlayOnStart && Sound != Guid.Empty && Node.Get<TimelineTrack>()?.Controls(AssetKind.Audio) != true) Play();
    }

    public void Play() => PlaySection(null, Sound, 0, double.PositiveInfinity, 1);

    internal void PlaySection(TimelineTrack? owner, Guid asset, double start, double end, float speed)
    {
        var scene = Node.Scene;
        if (!Enabled || !IsAlive || !Node.ActiveInHierarchy || scene.Assets == null || !scene.Audio.Active)
            throw new InvalidOperationException("Audio playback requires an active source and project.");
        Validate();
        var stream = Streaming ? scene.Assets.StreamAudio(asset) : null;
        var next = stream == null ? scene.Assets.AcquireAudio(asset) : null;
        Stop();
        Stream = stream;
        Lease = next;
        TimelineOwner = owner;
        TimelineRate = speed;
        int rate = stream?.SampleRate ?? next!.Value.SampleRate;
        SectionEnd = (int)Math.Min(stream?.Frames ?? next!.Value.Frames, Math.Ceiling(end * rate));
        Cursor = start * rate;
        if (Cursor >= SectionEnd) { Stop(); return; }
        Starved = 0;
        Parameters = default;
        Completed = false;
        PlaybackError = null;
        if (scene.Audio.OutputEnabled) stream?.PrepareWindow((int)Cursor, owner == null && Loop);
        scene.Audio.Register(this);
        if (owner == null && NoiseRadius > 0)
        {
            var point = Node.World.Translation;
            foreach (var node in scene.Nodes)
                if (node != Node) node.Get<NavigationAgent>()?.Hear(point, NoiseRadius);
        }
    }

    public void Seek(double seconds)
    {
        if (!Playing || !double.IsFinite(seconds) || seconds < 0 || seconds > Duration)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        if (seconds == Duration)
        {
            if (!Loop) { Stop(); return; }
            seconds = 0;
        }
        var mixer = Node.Scene.Audio;
        lock (mixer.Gate)
        {
            int frames = SectionEnd;
            Cursor = Math.Min(double.BitDecrement(frames), seconds * (Stream?.SampleRate ?? Lease!.Value.SampleRate));
            if (mixer.OutputEnabled) Stream?.PrepareWindow((int)Cursor, Loop);
            Completed = false;
            PlaybackError = null;
            LowPass = 0;
        }
    }

    internal void Validate()
    {
        if (!Enum.IsDefined(Bus) || !(MinDistance > 0 && MaxDistance > MinDistance && float.IsFinite(MaxDistance) &&
            NoiseRadius >= 0 && float.IsFinite(NoiseRadius) && ReverbSend is >= 0 and <= 1 && Volume is >= 0 and <= 2 && Pitch is >= 0.1f and <= 4))
            throw new InvalidDataException("Invalid audio source.");
    }

    public override void Stop()
    {
        if (!Playing) return;
        Node.Scene.Audio.Unregister(this);
        Stream?.Dispose();
        Stream = null;
        TimelineOwner = null;
        LowPass = 0;
        Occluded = false;
        Lease?.Dispose();
        Lease = null;
        Cursor = 0;
        Paused = false;
    }
}

internal readonly record struct MixParameters(bool Active, bool Loop, bool Spatial, bool Occluded,
    float Left, float Right, float ReverbSend, double Step);

public sealed class AudioMixer
{
    public const int SampleRate = 48000;
    private readonly float[] _gain = [1, 1, 1, 1];
    private readonly List<AudioSource> _voices = [];
    // Never acquire a device lock while holding Gate. The worker serializes one block at a time.
    internal readonly Lock Gate = new();
    private WaveDevice? _device;
    private float _outputGain = 1;
    private bool _paused;
    private long _mixedFrames;
    public long MixedFrames => Interlocked.Read(ref _mixedFrames);
    public int MixerThreadId => _device?.ThreadId ?? 0;
    private double _retry;
    private RoomReverb? _room;
    public bool ReverbActive { get { lock (Gate) return _room?.Active == true; } }
    private EngineHost? _engine;
    private SceneWorld? _world;
    internal AudioListener? Listener;
    public float Master { get; set; } = 1;
    public int Voices => _voices.Count;
    public bool Active => _engine != null;
    public bool DeviceOpen => _device != null;
    public bool OutputEnabled
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (!value) ResetOutput();
        }
    }
    public string PreferredOutput { get; private set; } = "";
    public string? ActiveOutput => _device?.Output;
    public static string[] Outputs() => WaveDevice.Outputs().Keys.ToArray();

    /// <summary>An empty name selects the system default. Missing outputs fall back to that default.</summary>
    public void SelectOutput(string name)
    {
        if (name == null || name.Length > 96 || name.Any(char.IsControl)) throw new ArgumentException("Invalid output name.");
        if (name == PreferredOutput) return;
        PreferredOutput = name;
        ResetOutput();
    }

    public float Volume(AudioBus bus)
    {
        if (!Enum.IsDefined(bus)) throw new ArgumentOutOfRangeException(nameof(bus));
        return _gain[(int)bus];
    }

    public void SetVolume(AudioBus bus, float gain)
    {
        if (!Enum.IsDefined(bus) || !(gain is >= 0 and <= 2)) throw new ArgumentOutOfRangeException(nameof(gain));
        _gain[(int)bus] = gain;
    }

    internal void Start(SceneWorld world, EngineHost engine)
    {
        _world = world;
        _engine = engine;
        _retry = 0;
        _mixedFrames = 0;
        _paused = false;
    }

    internal void Register(AudioSource source)
    {
        if (_voices.Count >= 128) _voices[0].Stop();
        lock (Gate) _voices.Add(source);
    }

    internal void Unregister(AudioSource source)
    {
        lock (Gate) _voices.Remove(source);
    }

    // Only the simulation thread removes sources, releases asset leases and emits engine logs.
    private void Retire()
    {
        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            var voice = _voices[i];
            if (!voice.Completed) continue;
            string? message = voice.PlaybackError;
            voice.Stop();
            if (message != null) _engine?.Log(LogSeverity.Warning, "Audio", $"Stopped damaged stream: {message}");
        }
    }

    // Evaluate the scene graph and PhysX only on the simulation thread. Publish one coherent block.
    private void Publish()
    {
        if (!(Master is >= 0 and <= 2)) throw new ArgumentException("Invalid master gain.");
        Span<MixParameters> states = stackalloc MixParameters[_voices.Count];
        states.Clear();
        var ear = Listener?.Node ?? _world?.Settings.MainCamera?.Node;
        var listener = ear?.World ?? Matrix4x4.Identity;
        var right = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, listener));
        for (int v = _voices.Count - 1; v >= 0; v--)
        {
            var voice = _voices[v];
            if (voice.Completed || voice.Paused || !voice.IsAlive || !voice.Enabled || !voice.Node.ActiveInHierarchy) continue;
            voice.Validate();
            var clip = voice.Lease?.Value;
            var stream = voice.Stream;
            int rate = stream?.SampleRate ?? clip!.SampleRate;
            float leftGain = voice.Volume * _gain[(int)voice.Bus], rightGain = leftGain;
            voice.Occluded = false;
            if (voice.Spatial)
            {
                var delta = voice.Node.World.Translation - listener.Translation;
                float distance = delta.Length();
                float pan = distance < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(delta / distance, right), -1, 1);
                float gain = 1 - Math.Clamp((distance - voice.MinDistance) / (voice.MaxDistance - voice.MinDistance), 0, 1);
                if (voice.OcclusionLayers != 0 && distance > 1e-4f && gain > 0)
                {
                    var hits = voice.Node.Scene.Physics.RaycastAll(listener.Translation, delta, distance,
                        voice.OcclusionLayers, false, ear?.Get<Collider>());
                    foreach (var hit in hits)
                    {
                        if (hit.Collider.Node == voice.Node) continue;
                        gain *= 0.28f;
                        voice.Occluded = true;
                        break;
                    }
                }
                leftGain *= gain * MathF.Sqrt((1 - pan) / 2);
                rightGain *= gain * MathF.Sqrt((1 + pan) / 2);
            }
            bool timed = voice.TimelineOwner != null;
            double step = (double)rate * (timed ? voice.TimelineRate : voice.Pitch) / SampleRate;
            states[v] = new(true, !timed && voice.Loop, voice.Spatial, voice.Occluded, leftGain, rightGain, voice.ReverbSend, step);
        }
        lock (Gate)
        {
            for (int i = 0; i < states.Length; i++) _voices[i].Parameters = states[i];
            _outputGain = Master;
        }
    }

    internal void Pump(double seconds)
    {
        Retire();
        if (!OutputEnabled || (_voices.Count == 0 && !ReverbActive && _device?.Failure == null)) return;
        Publish();
        _retry -= seconds;
        if (_retry <= 0)
        {
            try
            {
                if (_device == null)
                {
                    _device = new WaveDevice(PreferredOutput, this, _paused);
                    _engine!.Log(LogSeverity.Info, "Audio", "Windows PCM · 48 kHz stereo");
                }
                if (_device.Failure is { } failure)
                    throw new IOException("Audio worker stopped: " + failure.Message, failure);
                _device.Wake();
                return;
            }
            catch (IOException error)
            {
                _device?.Dispose();
                _device = null;
                _retry = 3;
                _engine!.Log(LogSeverity.Warning, "Audio", error.Message);
            }
        }
        if (_paused) return;
        // A missing device must not keep non-looping voices resident forever.
        Span<float> silent = stackalloc float[1024];
        int frames = (int)(Math.Min(seconds, 1) * SampleRate);
        while (frames > 0 && (Voices > 0 || ReverbActive))
        {
            int count = Math.Min(frames, silent.Length / 2);
            if (!MixOutput(silent[..(count * 2)])) break;
            frames -= count;
        }
        Retire();
    }

    /// <summary>Deterministic offline mix. May wait for a requested stream page.</summary>
    public void Mix(Span<float> stereo) => Mix(stereo, realtime: false);

    /// <summary>Keep other voices running if a page is late. Resume the delayed voice from the missing frame.</summary>
    public void MixRealtime(Span<float> stereo) => Mix(stereo, realtime: true);

    private void Mix(Span<float> stereo, bool realtime)
    {
        if (stereo.Length % 2 != 0) throw new ArgumentException("Invalid stereo buffer.");
        Retire();
        Publish();
        lock (Gate)
        {
            while (stereo.Length > 0)
            {
                int length = Math.Min(stereo.Length, 2048);
                MixBlock(stereo[..length], realtime);
                stereo = stereo[length..];
            }
        }
        Retire();
    }

    internal bool MixOutput(Span<float> stereo)
    {
        lock (Gate)
        {
            if (!MixBlock(stereo, true)) return false;
            Interlocked.Add(ref _mixedFrames, stereo.Length / 2);
            return true;
        }
    }

    private bool MixBlock(Span<float> stereo, bool realtime)
    {
        stereo.Clear();
        Span<float> send = stackalloc float[stereo.Length / 2];
        send.Clear();
        bool active = _room?.Active == true;
        for (int v = _voices.Count - 1; v >= 0; v--)
        {
            var voice = _voices[v];
            var parameters = voice.Parameters;
            if (!parameters.Active || voice.Completed) continue;
            active = true;
            var clip = voice.Lease?.Value;
            var stream = voice.Stream;
            int channels = stream?.Channels ?? clip!.Channels;
            int frames = voice.SectionEnd;
            float leftGain = parameters.Left, rightGain = parameters.Right;
            double step = parameters.Step;
            if (parameters.ReverbSend > 0) _room ??= new();
            double cursor = voice.Cursor;
            int ready = realtime && stream != null ? 0 : frames;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                int a = (int)cursor;
                if (a >= ready)
                {
                    try { ready = stream!.PrepareWindow(a, parameters.Loop); }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        voice.PlaybackError = error.Message;
                        voice.Completed = true;
                        break;
                    }
                    if (a >= ready)
                    {
                        Interlocked.Add(ref voice.Starved, (stereo.Length - i) / 2);
                        break;
                    }
                }
                int b = a + 1 < frames ? a + 1 : parameters.Loop ? 0 : a;
                float t = (float)(cursor - a);
                float left = Sample(0);
                float rightSample = channels == 1 ? left : Sample(1);
                if (parameters.Spatial)
                {
                    float mono = (left + rightSample) / 2;
                    voice.LowPass += (mono - voice.LowPass) * (parameters.Occluded ? 0.12f : 1);
                    left = rightSample = voice.LowPass;
                }
                send[i / 2] += (left * leftGain + rightSample * rightGain) * 0.5f * parameters.ReverbSend;
                stereo[i] += left * leftGain;
                stereo[i + 1] += rightSample * rightGain;
                cursor += step;
                if (cursor < frames) continue;
                if (!parameters.Loop) { cursor = frames; voice.Completed = true; break; }
                cursor %= frames;
                if (realtime && stream != null) ready = 0;

                float Sample(int channel) => float.Lerp(Read(a * channels + channel), Read(b * channels + channel), t);
                float Read(int index) => stream == null ? clip!.Samples[index] : stream.Sample(index);
            }
            Volatile.Write(ref voice.Cursor, cursor);
        }
        _room?.Mix(send, stereo);
        for (int i = 0; i < stereo.Length; i++) stereo[i] = Math.Clamp(stereo[i] * _outputGain, -1, 1);
        return active;
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        try { _device?.Pause(paused); }
        catch (IOException error)
        {
            _engine?.Log(LogSeverity.Warning, "Audio", error.Message);
            ResetOutput();
        }
    }

    public void ResetOutput()
    {
        _device?.Dispose();
        _device = null;
        _retry = 0;
    }

    internal void Stop()
    {
        ResetOutput();
        while (_voices.Count != 0) _voices[^1].Stop();
        _room = null;
        Listener = null;
        _world = null;
        _engine = null;
    }
}
