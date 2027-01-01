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
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float LowFrequencySend { get; set; }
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
    internal float LowPass, BassA, BassB;
    internal BinauralFilter? Binaural;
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
        if (stream != null && scene.Audio.OutputEnabled && Volume != 0 && scene.Audio.Volume(Bus) != 0)
            stream.PrepareWindow((int)Cursor, owner == null && Loop);
        scene.Audio.Register(this);
        if (owner == null && NoiseRadius > 0)
        {
            var point = Node.World.Translation;
            foreach (var agent in scene.Components<NavigationAgent>())
                if (agent.Node != Node) agent.Hear(point, NoiseRadius);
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
            if (Stream != null && mixer.OutputEnabled && Volume != 0 && mixer.Volume(Bus) != 0)
                Stream.PrepareWindow((int)Cursor, Loop);
            Completed = false;
            PlaybackError = null;
            LowPass = BassA = BassB = 0;
            Binaural?.Reset();
        }
    }

    internal void Validate()
    {
        if (!Enum.IsDefined(Bus) || !(MinDistance > 0 && MaxDistance > MinDistance && float.IsFinite(MaxDistance) &&
            NoiseRadius >= 0 && float.IsFinite(NoiseRadius) && ReverbSend is >= 0 and <= 1 &&
            LowFrequencySend is >= 0 and <= 1 && Volume is >= 0 and <= 2 && Pitch is >= 0.1f and <= 4))
            throw new InvalidDataException("Invalid audio source.");
    }

    public override void Stop()
    {
        if (!Playing) return;
        Node.Scene.Audio.Unregister(this);
        Stream?.Dispose();
        Stream = null;
        TimelineOwner = null;
        Binaural = null;
        LowPass = BassA = BassB = 0;
        Occluded = false;
        Lease?.Dispose();
        Lease = null;
        Cursor = 0;
        Paused = false;
    }
}

internal readonly record struct MixParameters(bool Active, bool Loop, bool Spatial, bool Occluded,
    float Left, float Right, float ReverbSend, float LowFrequencySend, float Azimuth, float Elevation, double Step);

/// <summary>Sample and filter storage held by registered voices. Device and starvation
/// counters accumulate since mixer start. One missed output frame on two voices counts twice.</summary>
public readonly record struct AudioStatistics(int Voices, int Streams, long ResidentSampleBytes, long StreamBufferBytes,
    int ReverbBufferBytes, int BinauralBufferBytes, long StarvedVoiceFrames, long DeviceFrames);

public sealed partial class AudioMixer
{
    public const int SampleRate = 48000;
    private readonly float[] _gain = [1, 1, 1, 1];
    private readonly List<AudioSource> _voices = [];
    // Never acquire a device lock while holding Gate. The worker serializes one block at a time.
    internal readonly Lock Gate = new();
    private WaveDevice? _device;
    private Kemar? _hrtf;
    public bool Headphones => _hrtf != null;
    private float _outputGain = 1;
    private bool _paused;
    private long _mixedFrames, _starvedVoiceFrames;
    private HashSet<float[]>? _measuredClips;
    public long MixedFrames => Interlocked.Read(ref _mixedFrames);
    public int MixerThreadId => _device?.ThreadId ?? 0;
    private double _retry;
    private RoomReverb? _room;
    public bool ReverbActive { get { lock (Gate) return _room?.Active == true; } }
    public int ReverbBufferBytes { get { lock (Gate) return _room?.BufferedBytes ?? 0; } }
    private EngineHost? _engine;
    private SceneWorld? _world;
    internal AudioListener? Listener;
    public float Master { get; set; } = 1;
    public int Voices => _voices.Count;
    /// <summary>Read on the simulation thread. Shared PCM arrays count once, even when
    /// many voices play the same asset. Stream pages and device counters are sampled
    /// without waiting for the output worker or initiating any page reads.</summary>
    public AudioStatistics Statistics
    {
        get
        {
            int streams = 0, filters = 0;
            long resident = 0, pages = 0;
            foreach (var voice in _voices)
            {
                if (voice.Stream is { } stream)
                {
                    streams++;
                    pages += stream.BufferedBytes;
                }
                else if (voice.Lease?.Value.Samples is { } samples && (_measuredClips ??= []).Add(samples))
                    resident += (long)samples.Length * sizeof(float);
                filters += voice.Binaural?.BufferedBytes ?? 0;
            }
            _measuredClips?.Clear();
            return new(Voices, streams, resident, pages, _room?.BufferedBytes ?? 0, filters,
                Interlocked.Read(ref _starvedVoiceFrames), MixedFrames);
        }
    }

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
    public SpeakerLayout PreferredLayout { get; private set; } = SpeakerLayout.Stereo;
    public SpeakerLayout? ActiveLayout => _device?.Layout;
    public static string[] Outputs() => WaveDevice.Outputs().Keys.ToArray();

    /// <summary>An empty name selects the system default. Missing outputs fall back to that default.</summary>
    public void SelectOutput(string name) => SelectOutput(name, PreferredLayout, Headphones);

    public void SelectOutput(string name, SpeakerLayout layout) => SelectOutput(name, layout, false);

    public void SelectOutput(string name, SpeakerLayout layout, bool headphones)
    {
        if (!Enum.IsDefined(layout)) throw new ArgumentOutOfRangeException(nameof(layout));
        if (name == null || name.Length > 96) throw new ArgumentException("Invalid output name.");
        foreach (char c in name)
            if (char.IsControl(c)) throw new ArgumentException("Invalid output name.");
        if (headphones && layout != SpeakerLayout.Stereo) throw new ArgumentException("Headphones require stereo.");
        if (name == PreferredOutput && layout == PreferredLayout && headphones == Headphones) return;
        var table = headphones ? _hrtf ?? Kemar.Acquire() : null;
        ResetOutput();
        PreferredOutput = name;
        PreferredLayout = layout;
        _hrtf = table;
        if (!headphones)
            foreach (var voice in _voices) voice.Binaural = null;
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
        _mixedFrames = _starvedVoiceFrames = 0;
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
        // Pump may go idle without another Publish once the last tail expires.
        if (_voices.Count == 0 && _room != null)
            lock (Gate)
                if (!_room.Active) _room = null;
    }

    // Evaluate the scene graph and PhysX only on the simulation thread. Publish one coherent block.
    private void Publish(SpeakerLayout layout)
    {
        if (!(Master is >= 0 and <= 2)) throw new ArgumentException("Invalid master gain.");
        Span<MixParameters> states = stackalloc MixParameters[_voices.Count];
        states.Clear();
        RoomReverb? room = null;
        var ear = Listener?.Node ?? _world?.ActiveCamera?.Node;
        var listener = ear?.World ?? Matrix4x4.Identity;
        var right = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, listener));
        var forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, listener));
        bool vertical = Headphones || layout == SpeakerLayout.Surround714 || PreferredLayout == SpeakerLayout.Surround714;
        var up = vertical ? Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, listener)) : Vector3.Zero;
        if (!float.IsFinite(right.LengthSquared() + forward.LengthSquared() + up.LengthSquared()))
            throw new InvalidDataException("Invalid listener orientation.");
        for (int v = _voices.Count - 1; v >= 0; v--)
        {
            var voice = _voices[v];
            if (voice.Completed || voice.Paused || !voice.IsAlive || !voice.Enabled || !voice.Node.ActiveInHierarchy) continue;
            voice.Validate();
            var clip = voice.Lease?.Value;
            var stream = voice.Stream;
            int rate = stream?.SampleRate ?? clip!.SampleRate;
            float leftGain = voice.Volume * _gain[(int)voice.Bus], rightGain = leftGain;
            float azimuth = 0, elevation = 0;
            voice.Occluded = false;
            if (voice.Spatial)
            {
                var delta = voice.Node.World.Translation - listener.Translation;
                float distance = delta.Length();
                float pan = distance < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(delta / distance, right), -1, 1);
                if (distance > 1e-6f)
                {
                    azimuth = float.RadiansToDegrees(MathF.Atan2(Vector3.Dot(delta, right), Vector3.Dot(delta, forward)));
                    if (vertical)
                        elevation = float.RadiansToDegrees(MathF.Asin(Math.Clamp(Vector3.Dot(delta / distance, up), -1, 1)));
                }
                float gain = 1 - Math.Clamp((distance - voice.MinDistance) / (voice.MaxDistance - voice.MinDistance), 0, 1);
                if (voice.OcclusionLayers != 0 && distance > 1e-4f && gain > 0 &&
                    voice.Node.Scene.Physics.RaycastAny(listener.Translation, delta, distance,
                        voice.OcclusionLayers, false, ear?.Get<Collider>(), voice.Node.Get<Collider>()))
                {
                    gain *= 0.28f;
                    voice.Occluded = true;
                }
                leftGain *= gain * MathF.Sqrt((1 - pan) / 2);
                rightGain *= gain * MathF.Sqrt((1 + pan) / 2);
            }
            // Allocate delay lines on the simulation thread before publishing
            // the first wet block. The output worker must not allocate them.
            if (voice.ReverbSend > 0) room ??= _room ?? new();
            bool timed = voice.TimelineOwner != null;
            double step = (double)rate * (timed ? voice.TimelineRate : voice.Pitch) / SampleRate;
            states[v] = new(true, !timed && voice.Loop, voice.Spatial, voice.Occluded, leftGain, rightGain,
                voice.ReverbSend, voice.LowFrequencySend, azimuth, elevation, step);
        }
        lock (Gate)
        {
            for (int i = 0; i < states.Length; i++)
            {
                var voice = _voices[i];
                voice.Parameters = states[i];
                if (!voice.Spatial) voice.Binaural = null;
                else if (Headphones && states[i].Active && (states[i].Left != 0 || states[i].Right != 0))
                    voice.Binaural ??= new();
            }
            if (room != null || _room?.Active != true) _room = room;
            _outputGain = Master;
        }
    }

    internal void Pump(double seconds)
    {
        Retire();
        if (!OutputEnabled || (_voices.Count == 0 && !ReverbActive && _device?.Failure == null)) return;
        Publish(PreferredLayout);
        _retry -= seconds;
        if (_retry <= 0)
        {
            try
            {
                if (_device == null)
                {
                    _device = new WaveDevice(PreferredOutput, PreferredLayout, this, _paused);
                    _engine!.Log(LogSeverity.Info, "Audio", $"Windows PCM · 48 kHz · {(int)_device.Layout} channels (requested {(int)PreferredLayout})");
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
            if (!MixOutput(silent[..(count * 2)], SpeakerLayout.Stereo)) break;
            frames -= count;
        }
        Retire();
    }

    /// <summary>Deterministic offline mix. May wait for a requested stream page.</summary>
    public void Mix(Span<float> stereo) => Mix(stereo, SpeakerLayout.Stereo, realtime: false);
    public void Mix(Span<float> samples, SpeakerLayout layout) => Mix(samples, layout, realtime: false);

    /// <summary>Keep other voices running if a page is late. Resume the delayed voice from the missing frame.</summary>
    public void MixRealtime(Span<float> stereo) => Mix(stereo, SpeakerLayout.Stereo, realtime: true);
    public void MixRealtime(Span<float> samples, SpeakerLayout layout) => Mix(samples, layout, realtime: true);

    private void Mix(Span<float> samples, SpeakerLayout layout, bool realtime)
    {
        if (!Enum.IsDefined(layout)) throw new ArgumentOutOfRangeException(nameof(layout));
        if (samples.Length % (int)layout != 0) throw new ArgumentException("Invalid interleaved audio buffer.");
        Retire();
        Publish(layout);
        lock (Gate)
        {
            while (samples.Length > 0)
            {
                int length = Math.Min(samples.Length, 1024 * (int)layout);
                MixBlock(samples[..length], layout, realtime);
                samples = samples[length..];
            }
        }
        Retire();
    }

    internal bool MixOutput(Span<float> samples, SpeakerLayout layout)
    {
        lock (Gate)
        {
            if (!MixBlock(samples, layout, true)) return false;
            Interlocked.Add(ref _mixedFrames, samples.Length / (int)layout);
            return true;
        }
    }

    private void Starve(AudioSource voice, int frames)
    {
        Interlocked.Add(ref voice.Starved, frames);
        Interlocked.Add(ref _starvedVoiceFrames, frames);
    }

    private bool MixBlock(Span<float> samples, SpeakerLayout layout, bool realtime)
    {
        samples.Clear();
        int stride = (int)layout;
        int frameCount = samples.Length / stride;
        Span<float> send = _room == null ? [] : stackalloc float[frameCount];
        send.Clear();
        Span<float> bed = stackalloc float[(int)SpeakerLayout.Surround714];
        bool active = _room?.Active == true;
        for (int v = _voices.Count - 1; v >= 0; v--)
        {
            var voice = _voices[v];
            var parameters = voice.Parameters;
            if (!parameters.Active || voice.Completed) continue;
            active = true;
            if (parameters.Left == 0 && parameters.Right == 0)
            {
                if (voice.Binaural is { } delayed)
                {
                    delayed.Aim(_hrtf!, parameters.Azimuth, parameters.Elevation);
                    if (stride != 2 || delayed.Drain(samples)) voice.Binaural = null;
                }
                AdvanceSilent(voice, parameters, frameCount);
                continue;
            }
            var clip = voice.Lease?.Value;
            var stream = voice.Stream;
            int channels = stream?.Channels ?? clip!.Channels;
            if (stride == 2 && channels is 1 or 2 && parameters.Step == 1 &&
                voice.Cursor == Math.Truncate(voice.Cursor) && parameters.ReverbSend == 0)
            {
                try { MixContiguousStereo(voice, clip, stream, channels, samples, realtime); }
                catch (Exception error) when (realtime && stream != null &&
                    error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    voice.PlaybackError = error.Message;
                    voice.Completed = true;
                }
                continue;
            }
            uint mask = stream?.ChannelMask ?? clip!.ChannelMask;
            int frames = voice.SectionEnd;
            float leftGain = parameters.Left, rightGain = parameters.Right;
            float gain = parameters.Spatial ? MathF.Sqrt(leftGain * leftGain + rightGain * rightGain) : leftGain;
            float bedGain = gain;
            bool elevated = parameters.Spatial && layout == SpeakerLayout.Surround714 && parameters.Elevation > 0;
            var heights = elevated ? SpeakerPair.Heights(parameters.Azimuth, parameters.Elevation, ref bedGain) : default;
            var pair = parameters.Spatial && stride > 2 ? SpeakerPair.Surround(layout, parameters.Azimuth, bedGain) :
                new SpeakerPair(0, 1, leftGain, rightGain);
            var binaural = stride == 2 && parameters.Spatial ? voice.Binaural : null;
            if (binaural != null) binaural.Aim(_hrtf!, parameters.Azimuth, parameters.Elevation);
            else voice.Binaural?.Reset();
            float bass = stride > 2 ? parameters.LowFrequencySend * gain : 0;
            if (bass == 0) voice.BassA = voice.BassB = 0;
            double step = parameters.Step;
            double cursor = voice.Cursor;
            int ready = realtime && stream != null ? 0 : frames;
            for (int i = 0, frame = 0; i < samples.Length; i += stride, ++frame)
            {
                int a = (int)cursor;
                if (a >= frames)
                {
                    // Drain the last impulse even if a non-looping clip ends on a block boundary.
                    if (binaural == null || binaural.Drain(samples[i..])) voice.Completed = true;
                    break;
                }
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
                        Starve(voice, frameCount - frame);
                        break;
                    }
                }
                int b = a + 1 < frames ? a + 1 : parameters.Loop ? 0 : a;
                float t = (float)(cursor - a);
                float left, rightSample, dry = 0;
                if (channels > 2)
                {
                    for (int j = 0; j < channels; j++)
                    {
                        bed[j] = Sample(j);
                        if (j != 3) dry += bed[j];
                    }
                    dry /= channels - 1;
                    if (stride > 2) samples[i + 3] += bed[3] * gain;
                    if (parameters.Spatial) left = rightSample = dry;
                    else SurroundBed.Route(bed[..channels], mask, samples.Slice(i, stride), gain, out left, out rightSample);
                }
                else
                {
                    left = Sample(0);
                    rightSample = channels == 1 ? left : Sample(1);
                }
                if (parameters.Spatial)
                {
                    float mono = (left + rightSample) / 2;
                    voice.LowPass += (mono - voice.LowPass) * (parameters.Occluded ? 0.12f : 1);
                    left = rightSample = voice.LowPass;
                }
                bool multichannel = channels > 2 && !parameters.Spatial;
                if (!multichannel) dry = (left + rightSample) * 0.5f;
                if (parameters.ReverbSend > 0)
                {
                    float wet = multichannel ? dry * gain : (left * leftGain + rightSample * rightGain) * 0.5f;
                    send[frame] += wet * parameters.ReverbSend;
                }
                if (binaural != null)
                    binaural.Mix(dry * gain, ref samples[i], ref samples[i + 1]);
                else
                {
                    samples[i + pair.A] += left * pair.GainA;
                    samples[i + pair.B] += rightSample * pair.GainB;
                    if (elevated)
                    {
                        var top = samples.Slice(i + 8, 4);
                        (new Vector4(top) + heights * dry).CopyTo(top);
                    }
                }
                if (bass > 0)
                {
                    // Two cascaded 120 Hz one-pole filters, 1 - exp(-2*pi*120/48000).
                    const float cutoff = 0.01558524f;
                    voice.BassA += (dry - voice.BassA) * cutoff;
                    voice.BassB += (voice.BassA - voice.BassB) * cutoff;
                    samples[i + 3] += bass * voice.BassB;
                }
                cursor += step;
                if (cursor < frames) continue;
                if (!parameters.Loop)
                {
                    cursor = frames;
                    if (binaural == null) { voice.Completed = true; break; }
                    continue;
                }
                cursor %= frames;
                if (realtime && stream != null) ready = 0;

                float Sample(int channel) => float.Lerp(Read(a * channels + channel), Read(b * channels + channel), t);
                float Read(int index) => stream == null ? clip!.Samples[index] : stream.Sample(index);
            }
            Volatile.Write(ref voice.Cursor, cursor);
        }
        _room?.Mix(send, samples, stride);
        for (int i = 0; i < samples.Length; i++) samples[i] = Math.Clamp(samples[i] * _outputGain, -1, 1);
        return active;
    }

    private static void AdvanceSilent(AudioSource voice, in MixParameters state, int count)
    {
        voice.LowPass = voice.BassA = voice.BassB = 0;
        double cursor = voice.Cursor;
        int end = voice.SectionEnd;
        if (state.Step == 1 && cursor == Math.Truncate(cursor))
        {
            cursor += count;
            if (cursor >= end) cursor = state.Loop ? cursor % end : end;
        }
        else
        {
            // Match the audible resampler's rounding even across multiple wraps in a block.
            for (int i = 0; i < count; i++)
            {
                cursor += state.Step;
                if (cursor < end) continue;
                if (!state.Loop) { cursor = end; break; }
                cursor %= end;
            }
        }
        Volatile.Write(ref voice.Cursor, cursor);
        if (cursor == end && voice.Binaural == null) voice.Completed = true;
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
