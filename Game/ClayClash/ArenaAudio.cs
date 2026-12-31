using System.Security.Cryptography;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;

namespace ClayClash;

internal sealed class ArenaAudio : IAssetStore, IDisposable
{
    private readonly SceneWorld _world = new();
    private readonly EngineHost _engine = new();
    private readonly AssetManager _assets;
    private readonly Dictionary<Guid, byte[]> _data = [];
    private readonly AudioSource _beat;
    private readonly AudioSource[] _voices = new AudioSource[10];
    private readonly Dictionary<string, Guid> _tracks = [];
    private int _next;
    internal AudioMixer Mixer => _world.Audio;

    public Stream OpenRead(AssetRecord record) => new MemoryStream(_data[record.Id], false);

    public ArenaAudio(bool output)
    {
        var catalog = new List<AssetRecord>();
        foreach (string name in new[] { "Bounce", "Punch", "Boing", "Snap", "Pop", "Bell", "Slam", "Tack", "Splat", "Squish", "Peel" })
        {
            using var stream = typeof(ArenaAudio).Assembly.GetManifestResourceStream($"ClayClash.Audio.{name}.t3a")
                ?? throw new InvalidDataException($"Missing track {name}.");
            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            var hash = SHA256.HashData(bytes);
            var id = new Guid(hash.AsSpan(0, 16));
            _data.Add(id, bytes);
            _tracks.Add(name, id);
            var key = Convert.ToHexString(hash);
            catalog.Add(new(id, name + ".t3a", AssetKind.Audio, key, key, bytes.Length, [], AssetStorage.Library));
        }
        _assets = new(new AssetCatalog(new(1, catalog.ToArray())), this, 2 * 1024 * 1024);
        AudioSource Source(string name)
        {
            var source = _world.Add<AudioSource>(_world.Create(name));
            source.PlayOnStart = source.Spatial = false;
            return source;
        }
        for (int i = 0; i < _voices.Length; i++) _voices[i] = Source($"FX {i}");
        _beat = Source("Bounce");
        _beat.Bus = AudioBus.Music;
        _beat.Loop = _beat.Streaming = true;
        _beat.Sound = _tracks["Bounce"];
        _world.Audio.OutputEnabled = output;
        _engine.Add(new SceneSimulation(_world, _assets));
        _engine.Start();
    }

    public void Play(Cue cue)
    {
        void Start(string name, float volume, float pitch)
        {
            var source = _voices[_next];
            _next = (_next + 1) % _voices.Length;
            source.Sound = _tracks[name];
            source.Volume = volume;
            source.Pitch = pitch;
            source.Play();
        }
        switch (cue)
        {
            case Cue.Swing: Start("Snap", .44f, 1.38f); break;
            case Cue.Smack: Start("Punch", .56f, 1.17f); Start("Tack", .79f, .93f); break;
            case Cue.Dash: Start("Squish", .46f, 1.34f); break;
            case Cue.Slam: Start("Slam", .68f, .93f); Start("Tack", .71f, .83f); break;
            case Cue.Out: Start("Boing", .8f, .59f); break;
            case Cue.Win: Start("Bell", .56f, 1.21f); Start("Pop", .71f, 1); break;
            case Cue.Bell: Start("Bell", .59f, 1); break;
            case Cue.Parry: Start("Punch", .36f, 1.83f); Start("Snap", .72f, .7f); break;
            case Cue.Land: Start("Splat", .72f, .92f); break;
            case Cue.Throw: Start("Squish", .74f, .83f); Start("Boing", .29f, .84f); break;
            case Cue.Footstep: Start("Tack", .16f, 1.32f); Start("Squish", .105f, 1.57f); break;
            case Cue.Peel: Start("Peel", .36f, 1.13f); break;
        }
    }

    public void Update(double seconds, bool active, bool music, bool muted, bool quiet)
    {
        _world.Audio.Master = active && !muted ? .82f : 0;
        if (!_beat.Playing && music) _beat.Play();
        _beat.Paused = !active || !music || muted;
        _beat.Volume = quiet ? .13f : .29f;
        _engine.Tick(Math.Clamp(seconds, 0, .1));
    }

    public void Dispose()
    {
        _engine.Dispose();
        _world.Dispose();
        _assets.Dispose();
    }
}
