using System.Security.Cryptography;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;

namespace Starfall;

// Feed embedded Toy3D audio pages and generated bells through the same engine mixer.
internal sealed class Soundtrack : IAssetStore, IDisposable
{
    private readonly SceneWorld _world = new();
    private readonly EngineHost _engine = new();
    private readonly AssetManager _assets;
    private readonly Dictionary<Guid, byte[]> _blobs = [];
    private readonly Dictionary<(Cue, int), Guid> _tones = [];
    private readonly AudioSource[] _pool = new AudioSource[14];
    private readonly AudioSource _music;
    private readonly Guid _arc;
    private int _next;
    internal AudioMixer Mixer => _world.Audio;
    internal AudioSource Music => _music;

    public Stream OpenRead(AssetRecord record) => new MemoryStream(_blobs[record.Id], writable: false);

    internal Soundtrack(bool output)
    {
        var records = new List<AssetRecord>();
        Guid Add(string name, byte[] data)
        {
            var hash = SHA256.HashData(data);
            var id = new Guid(hash.AsSpan(0, 16));
            if (_blobs.TryAdd(id, data))
            {
                string digest = Convert.ToHexString(hash);
                records.Add(new(id, name + ".t3a", AssetKind.Audio, digest, digest, data.Length, [], AssetStorage.Library));
            }
            return id;
        }
        Guid Embedded(string name)
        {
            using var stream = typeof(Soundtrack).Assembly.GetManifestResourceStream($"Starfall.Audio.{name}.t3a")
                ?? throw new InvalidDataException($"Missing audio track {name}.");
            byte[] data = new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);
            return Add(name, data);
        }
        var music = Embedded("Starglow");
        _arc = Embedded("Arc");
        foreach (var cue in Enum.GetValues<Cue>())
        for (int i = 0; i < (cue == Cue.Merge ? Chimes.Variations : 1); ++i)
        {
            using var buffer = new MemoryStream();
            AudioStream.Save(buffer, AudioClip.Decode(Chimes.Make(cue, i)));
            _tones[(cue, i)] = Add($"{cue}-{i}", buffer.ToArray());
        }
        _assets = new(new AssetCatalog(new(1, records.ToArray())), this, 2 * 1024 * 1024);
        AudioSource Source(string name)
        {
            var voice = _world.Add<AudioSource>(_world.Create(name));
            voice.PlayOnStart = voice.Spatial = false;
            return voice;
        }
        _music = Source("Starglow");
        _music.Bus = AudioBus.Music;
        _music.Loop = _music.Streaming = true;
        _music.Sound = music;
        _music.Volume = .27f;
        for (int i = 0; i < _pool.Length; i++) _pool[i] = Source($"Chime {i}");
        Mixer.OutputEnabled = output;
        _engine.Add(new SceneSimulation(_world, _assets));
        _engine.Start();
    }

    internal void Update(double elapsed, bool muted, bool musicOff, bool active = true)
    {
        Mixer.Master = muted || !active ? 0 : 1;
        bool pause = musicOff || muted || !active;
        if (!pause && !_music.Playing) _music.Play();
        _music.Paused = pause;
        _engine.Tick(Math.Clamp(elapsed, 0, .1));
    }

    internal void Play(Cue cue, int rank)
    {
        bool impact = cue is Cue.Merge or Cue.Charge or Cue.Win;
        if (impact) Start(_arc, cue == Cue.Merge ? .33f : .46f, 1.12f - Math.Min(rank, 12) * .016f);
        int note = cue == Cue.Merge ? Math.Clamp(rank - 2, 0, Chimes.Variations - 1) : 0;
        Start(_tones[(cue, note)], impact ? .96f : .72f, 1);
    }

    private void Start(Guid sound, float volume, float pitch)
    {
        var voice = _pool[_next];
        _next = (_next + 1) % _pool.Length;
        voice.Sound = sound;
        voice.Volume = volume;
        voice.Pitch = pitch;
        voice.Play();
    }

    public void Dispose()
    {
        _engine.Dispose();
        _world.Dispose();
        _assets.Dispose();
    }
}
