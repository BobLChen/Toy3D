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
    [EngineProperty] public bool Spatial { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float Volume { get; set; } = 1;
    [EngineProperty(Minimum = 0.1, Maximum = 4, Step = 0.05)] public float Pitch { get; set; } = 1;
    [EngineProperty(Minimum = 0.01)] public float MinDistance { get; set; } = 1;
    [EngineProperty(Minimum = 0.01)] public float MaxDistance { get; set; } = 35;
    public bool Paused { get; set; }
    public bool Playing => Lease != null;
    internal AssetLease<AudioClip>? Lease;
    internal double Cursor;

    public override void Start()
    {
        if (PlayOnStart && Sound != Guid.Empty) Play();
    }

    public void Play()
    {
        var scene = Node.Scene;
        if (!Enabled || !IsAlive || !Node.ActiveInHierarchy || scene.Assets == null || !scene.Audio.Active)
            throw new InvalidOperationException("Audio playback requires an active source and project.");
        Validate();
        var next = scene.Assets.AcquireAudio(Sound);
        Stop();
        Lease = next;
        scene.Audio.Register(this);
    }

    internal void Validate()
    {
        if (!Enum.IsDefined(Bus) || !(MinDistance > 0 && MaxDistance > MinDistance && float.IsFinite(MaxDistance) &&
            Volume is >= 0 and <= 2 && Pitch is >= 0.1f and <= 4))
            throw new InvalidDataException("Invalid audio source.");
    }

    public override void Stop()
    {
        if (Lease == null) return;
        Node.Scene.Audio.Unregister(this);
        Lease.Dispose();
        Lease = null;
        Cursor = 0;
        Paused = false;
    }
}

public sealed class AudioMixer
{
    public const int SampleRate = 48000;
    private readonly float[] _gain = [1, 1, 1, 1];
    private readonly List<AudioSource> _voices = [];
    private WaveDevice? _device;
    private bool _failed;
    private EngineHost? _engine;
    private SceneWorld? _world;
    internal AudioListener? Listener;
    public float Master { get; set; } = 1;
    public int Voices => _voices.Count;
    public bool Active => _engine != null;
    public bool DeviceOpen => _device != null;
    public bool OutputEnabled { get; set; }

    public void SetVolume(AudioBus bus, float gain)
    {
        if (!Enum.IsDefined(bus) || !(gain is >= 0 and <= 2)) throw new ArgumentOutOfRangeException(nameof(gain));
        _gain[(int)bus] = gain;
    }

    internal void Start(SceneWorld world, EngineHost engine)
    {
        _world = world;
        _engine = engine;
        _failed = false;
    }

    internal void Register(AudioSource source)
    {
        if (_voices.Count >= 128) _voices[0].Stop();
        _voices.Add(source);
    }

    internal void Unregister(AudioSource source) => _voices.Remove(source);

    internal void Pump(double seconds)
    {
        if (!OutputEnabled || _voices.Count == 0) return;
        if (!_failed)
        {
            try
            {
                if (_device == null)
                {
                    _device = new WaveDevice();
                    _engine!.Log(LogSeverity.Info, "Audio", "Windows PCM · 48 kHz stereo");
                }
                _device.Fill(this);
                return;
            }
            catch (IOException error)
            {
                _device?.Dispose();
                _device = null;
                _failed = true;
                _engine!.Log(LogSeverity.Warning, "Audio", error.Message);
            }
        }
        // A missing device must not keep non-looping voices resident forever.
        Span<float> silent = stackalloc float[1024];
        int frames = (int)(Math.Min(seconds, 1) * SampleRate);
        while (frames > 0 && Voices > 0)
        {
            int count = Math.Min(frames, silent.Length / 2);
            Mix(silent[..(count * 2)]);
            frames -= count;
        }
    }

    public void Mix(Span<float> stereo)
    {
        if (stereo.Length % 2 != 0 || !(Master is >= 0 and <= 2)) throw new ArgumentException("Invalid stereo buffer or volume.");
        stereo.Clear();
        var listener = Listener?.Node.World ?? _world?.Settings.MainCamera?.Node.World ?? Matrix4x4.Identity;
        var right = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, listener));
        for (int v = _voices.Count - 1; v >= 0; v--)
        {
            var voice = _voices[v];
            if (voice.Paused || !voice.IsAlive || !voice.Enabled || !voice.Node.ActiveInHierarchy) continue;
            voice.Validate();
            var clip = voice.Lease!.Value;
            float leftGain = Master * voice.Volume * _gain[(int)voice.Bus], rightGain = leftGain;
            if (voice.Spatial)
            {
                var delta = voice.Node.World.Translation - listener.Translation;
                float distance = delta.Length();
                float pan = distance < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(delta / distance, right), -1, 1);
                float gain = 1 - Math.Clamp((distance - voice.MinDistance) / (voice.MaxDistance - voice.MinDistance), 0, 1);
                leftGain *= gain * MathF.Sqrt((1 - pan) / 2);
                rightGain *= gain * MathF.Sqrt((1 + pan) / 2);
            }
            double step = (double)clip.SampleRate * voice.Pitch / SampleRate;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                int a = (int)voice.Cursor;
                int b = a + 1 < clip.Frames ? a + 1 : voice.Loop ? 0 : a;
                float t = (float)(voice.Cursor - a);
                float left = Sample(0);
                float rightSample = clip.Channels == 1 ? left : Sample(1);
                if (voice.Spatial) left = rightSample = (left + rightSample) / 2;
                stereo[i] += left * leftGain;
                stereo[i + 1] += rightSample * rightGain;
                voice.Cursor += step;
                if (voice.Cursor < clip.Frames) continue;
                if (!voice.Loop) { voice.Stop(); break; }
                voice.Cursor %= clip.Frames;

                float Sample(int channel) => float.Lerp(clip.Samples[a * clip.Channels + channel],
                    clip.Samples[b * clip.Channels + channel], t);
            }
        }
        for (int i = 0; i < stereo.Length; i++) stereo[i] = Math.Clamp(stereo[i], -1, 1);
    }

    internal void SetPaused(bool paused) => _device?.Pause(paused);

    internal void Stop()
    {
        while (_voices.Count != 0) _voices[^1].Stop();
        _device?.Dispose();
        _device = null;
        Listener = null;
        _world = null;
        _engine = null;
    }
}
