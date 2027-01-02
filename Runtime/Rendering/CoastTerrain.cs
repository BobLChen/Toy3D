using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Assets;
using Toy3D.Scenes;

namespace Toy3D.Rendering;

/// <summary>Nested heightfield rings. A virtual address names a level and tile, independent of its atlas slot.</summary>
internal sealed partial class CoastTerrain : IDisposable
{
    public const int Cells = 32, Side = Cells + 1, PageSize = Side * Side, Levels = 7;
    public const int TileSize = 16, Capacity = 64 + (Levels - 1) * 48;
    public const int MaxObjects = 65536;
    public const int AtlasSize = PageSize * Capacity, VirtualPages = Levels * 64;
    public const int TableOffset = 2 * AtlasSize, DirtyOffset = TableOffset + VirtualPages;
    public Vector4[] Table { get; } = new Vector4[VirtualPages];
    public Vector4[] Dirty { get; } = new Vector4[Capacity];
    public readonly record struct Address(int X, int Z, int Level)
    {
        public int Size => TileSize << Level;
        public int VirtualId => Level * 64 + (Z & 7) * 8 + (X & 7);
        public Vector2 Corner => new(X * Size, Z * Size);
    }

    public enum Kind { Ground, Boulder, Pine, Impostor, Grass, Building }
    // Props have a strictly positive radius. Its sign excludes a prop only from the main camera.
    // The item and all its vertices remain available to shadow views and secondary rays.
    public readonly record struct Item(Vector4 Bounds, Vector4 Shape, Vector4 Color)
    {
        public float Radius => MathF.Abs(Bounds.W);
        public bool Hidden => Bounds.W < 0;
    }
    private sealed class Page(Address key, int slot)
    {
        public readonly Address Key = key;
        public readonly int Slot = slot;
        private static readonly Vector4[] Flat = new Vector4[PageSize];
        private static readonly Vector4[] FlatEdges = new Vector4[4 * Cells];
        private Vector4[]? _originalEdges;
        public bool Stitched => _originalEdges != null;
        public Vector4[] Texels { get; private set; } = Flat;
        public Span<Vector4> AllocateSource() => Texels = new Vector4[PageSize];

        // Neighbours can only read the unstitched perimeter. Keep both rows
        // followed by the left/right pairs for the non-corner rows.
        public Vector4 BoundarySample(int index)
        {
            if (_originalEdges == null) return Texels[index];
            if (index < Side) return _originalEdges[index];
            if (index >= Cells * Side) return _originalEdges[Side + index - Cells * Side];
            int row = Math.DivRem(index, Side, out int column);
            System.Diagnostics.Debug.Assert(column is 0 or Cells);
            return _originalEdges[2 * (Side + row - 1) + (column == 0 ? 0 : 1)];
        }

        private Vector4[] SaveEdges()
        {
            if (Texels == Flat) return FlatEdges;
            var edges = new Vector4[4 * Cells];
            Texels.AsSpan(0, Side).CopyTo(edges);
            Texels.AsSpan(Cells * Side).CopyTo(edges.AsSpan(Side));
            for (int row = 1; row < Cells; row++)
            {
                int i = 2 * (Side + row - 1);
                edges[i] = Texels[row * Side];
                edges[i + 1] = Texels[row * Side + Cells];
            }
            return edges;
        }

        public Page BeginPatch(bool fresh)
        {
            // Only new pages are private to this build. Never change the shared
            // flat grid or arrays visible to a renderer or an older worker.
            var page = fresh ? this : (Page)MemberwiseClone();
            page._originalEdges ??= SaveEdges();
            if (!fresh || Texels == Flat) page.Texels = (Vector4[])Texels.Clone();
            return page;
        }

        public void RefreshBounds()
        {
            Low = float.MaxValue;
            High = float.MinValue;
            foreach (var v in Texels)
            {
                Low = Math.Min(Low, v.X);
                High = Math.Max(High, v.X);
            }
        }

        public readonly List<Item> Props = [];
        public bool Authored, Unavailable;
        public float Low = float.MaxValue, High = float.MinValue;
    }

    private readonly record struct Request(TerrainLayout Layout, Content Content, bool Partition);
    private readonly record struct Settings(bool Foliage, bool Grass, bool Pvs, bool Rebase, bool VirtualTexture,
        bool RuntimeTexture, float TreeDensity, float GrassDensity, bool Terrain = true, bool Beacon = true);
    private sealed record Batch(Request Key, Sampler Sampler, Dictionary<Address, Page> Pages, int NewCount, Page[] DirtyPages);
    private sealed record Pending(Request Key, CancellationTokenSource Stop, Task<Batch> Task);

    private Dictionary<Address, Page> _pages = [];
    private readonly Dictionary<((int X, int Y, int Z) Eye, TerrainLayout Layout), HashSet<Address>> _visibility = [];
    private readonly List<(int Slot, ReadOnlyMemory<Vector4> Values)> _changes = [];
    private (int X, int Y, int Z, Settings Features)? _cell;
    private Sampler _sampler = new(new(0, true, true, true, null), null);
    private Pending? _pending;
    private Request? _resident;
    private bool _disposed;
    public bool Loading => _pending != null;
    public int Cancelled { get; private set; }
    public int InvalidTiles { get; private set; }
    public int LoadedTiles { get; private set; }
    public int BakeCount { get; private set; }
    public int DirtyCount { get; private set; }
    public int CachedClusters => _visibility.Count;
    internal ReadOnlySpan<Vector4> Samples(Address address) => _pages[address].Texels;
    internal IEnumerable<Address> Addresses => _pages.Keys;
    public Vector3 Origin { get; private set; }
    public IReadOnlyList<(int Slot, ReadOnlyMemory<Vector4> Values)> Changes => _changes;
    private List<Item> _spare = [];
    public List<Item> Items { get; private set; } = [];
    public bool InstancesChanged { get; private set; }
    public bool GeometryChanged { get; private set; }
    public int Resident => _pages.Count;
    public int HiddenCells { get; private set; }
    public int VisibilityBuilds { get; private set; }
    public int Evicted { get; private set; }
    public const float BeaconY = 5.4f;
    public static readonly Vector3 Beacon = new(-10, BeaconY, -18);

    private const uint HashX = 0x8DA6B343u, HashZ = 0xD8163841u, HashSeed = 0xCB1AB31Fu;
    private const uint MixFirst = 0x7feb352du, MixSecond = 0x846ca68bu;

    public static uint Hash(int x, int z, int seed)
    {
        uint h = (uint)x * HashX ^ (uint)z * HashZ ^ (uint)seed * HashSeed;
        h = (h ^ (h >> 16)) * MixFirst;
        h = (h ^ (h >> 15)) * MixSecond;
        return h ^ (h >> 16);
    }

    public bool Update(Vector3 eye, int seed, bool foliage, bool grass, bool pvs) =>
        Update(eye, new(TerrainLayout.At(eye, true, true), new(seed, true, true, true, null), true),
            new(foliage, grass, pvs, true, true, true, 1, 1), null, false);

    public bool Update(Vector3 eye, Coast world, AssetManager assets, bool asynchronous = true,
        CameraPipelineSettings? settingsOverride = null)
    {
        bool On(RenderFeature feature) => settingsOverride?.IsEnabled(feature) ?? world.IsEnabled(feature);
        var layout = TerrainLayout.At(eye, On(RenderFeature.TerrainLOD), On(RenderFeature.GeometryClipmap));
        if (!On(RenderFeature.WorldStreaming) && _resident is { } last)
            layout = layout with { X = last.Layout.X, Z = last.Layout.Z };
        var content = new Content(world.Seed, On(RenderFeature.Heightmap), On(RenderFeature.ProceduralGeneration),
            On(RenderFeature.PCG), assets.Catalog, world.Beacon);
        var settings = new Settings(world.Foliage && On(RenderFeature.Foliage), world.Grass && On(RenderFeature.Grass),
            world.UsePvs && On(RenderFeature.PVS), On(RenderFeature.FloatingOrigin), On(RenderFeature.VirtualTexture),
            On(RenderFeature.RuntimeVirtualTexture), world.TreeDensity, world.GrassDensity, world.Terrain, world.Beacon);
        return Update(eye, new(layout, content, On(RenderFeature.WorldPartition)), settings, assets, asynchronous);
    }

    // When travel outpaces decoding, a neighboring region can still improve coverage. Never promote
    // stale content, a different layout mode, a retreating request, or a region after a teleport.
    private static bool Advances(Request resident, Request pending, Request target)
    {
        var layout = target.Layout;
        if (!target.Partition || pending.Content != target.Content || resident.Content != target.Content ||
            !pending.Partition || pending.Layout.Lod != layout.Lod || pending.Layout.Clipmap != layout.Clipmap) return false;
        long Distance(TerrainLayout from)
        {
            long dx = (long)from.X - layout.X, dz = (long)from.Z - layout.Z;
            return dx*dx + dz*dz;
        }
        long next = Distance(pending.Layout);
        return next <= 2 && next < Distance(resident.Layout);
    }

    private bool Update(Vector3 eye, Request request, Settings settings, AssetManager? assets, bool asynchronous)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        GeometryChanged = InstancesChanged = false;
        _changes.Clear();
        BakeCount = DirtyCount = 0;
        bool changed = false;
        bool wasLoading = Loading;
        if (_pending is { } pending)
        {
            bool useful = settings.Terrain && (pending.Key == request ||
                asynchronous && _resident is { } active && Advances(active, pending.Key, request));
            if (!useful && !pending.Stop.IsCancellationRequested)
            {
                pending.Stop.Cancel();
                Cancelled++;
            }
            if (pending.Task.IsCompleted || !asynchronous)
            {
                _pending = null;
                try
                {
                    var completed = pending.Task.GetAwaiter().GetResult();
                    if (!pending.Stop.IsCancellationRequested && useful && request.Content.Catalog == assets?.Catalog)
                    {
                        Commit(completed);
                        changed = true;
                    }
                }
                catch (OperationCanceledException) when (pending.Stop.IsCancellationRequested ||
                    (assets != null && pending.Key.Content.Catalog != assets.Catalog)) { }
                finally { pending.Stop.Dispose(); }
            }
        }
        if (!settings.Terrain && _resident != null)
        {
            Evicted += _pages.Count;
            _pages = [];
            _visibility.Clear();
            _resident = null;
            _sampler = new(new(0, false, false, false, null), null);
            LoadedTiles = InvalidTiles = 0;
            Array.Fill(Table, new Vector4(-1));
            changed = true;
        }
        if (settings.Terrain && _resident != request && _pending == null)
        {
            var sampler = request.Content == _sampler.Source ? _sampler : new Sampler(request.Content, assets);
            var reusable = _resident?.Content == request.Content && request.Partition ? _pages : null;
            if (asynchronous && _resident != null)
                _pending = StartBuild(request, sampler, reusable);
            else
            {
                Commit(Build(request, sampler, reusable, CancellationToken.None));
                changed = true;
            }
        }
        var cluster = ((int)MathF.Floor(eye.X / 8), (int)MathF.Floor(eye.Y / 8), (int)MathF.Floor(eye.Z / 8));
        settings = settings with { Pvs = settings.Terrain && settings.Pvs && AboveTerrain(eye) };
        var cell = (cluster.Item1, cluster.Item2, cluster.Item3, settings);
        if (!changed && _cell == cell && wasLoading == Loading) return false;
        bool rebake = settings.RuntimeTexture && _cell?.Features.RuntimeTexture == false;
        var previousSettings = _cell?.Features;
        _cell = cell;
        var previousOrigin = Origin;
        Origin = settings.Rebase ? new(MathF.Floor(eye.X / 128) * 128, 0, MathF.Floor(eye.Z / 128) * 128) : default;
        if (rebake)
        {
            DirtyCount = 0;
            foreach (var page in _pages.Values) Dirty[DirtyCount++] = Table[page.Key.VirtualId];
        }
        BakeCount = settings.RuntimeTexture ? DirtyCount : 0;
        (Items, _spare) = (_spare, Items);
        Rebuild(eye, cluster, settings);
        InstancesChanged = changed || previousOrigin != Origin ||
            !CollectionsMarshal.AsSpan(Items).SequenceEqual(CollectionsMarshal.AsSpan(_spare));
        // A new observer cell can change visibility without moving a single vertex. Only content,
        // source settings, the local origin or a change in the beacon's residency affect geometry.
        bool sameSources = previousSettings is { } prior && (prior with { Pvs = settings.Pvs }) == settings;
        GeometryChanged = InstancesChanged && (changed || previousOrigin != Origin || !sameSources || Items.Count != _spare.Count);
        return true;
    }

    // Reserve physical slots in a private snapshot. Commit only after all tiles are ready.
    // Isolate worker captures so a frame within the resident region does not allocate a closure.
    private static Pending StartBuild(Request request, Sampler sampler, Dictionary<Address, Page>? reusable)
    {
        var stop = new CancellationTokenSource();
        return new(request, stop, Task.Run(() => Build(request, sampler, reusable, stop.Token), stop.Token));
    }

    private static Batch Build(Request request, Sampler sampler, Dictionary<Address, Page>? reusable, CancellationToken token)
    {
        var keys = request.Layout.Pages();
        if (keys.Length > Capacity) throw new InvalidOperationException("Terrain residency budget exceeded.");
        bool[] used = new bool[Capacity], mapped = new bool[VirtualPages];
        foreach (var key in keys)
        {
            if (mapped[key.VirtualId]) throw new InvalidOperationException("Conflicting virtual addresses.");
            mapped[key.VirtualId] = true;
            if (reusable != null && reusable.TryGetValue(key, out var page)) used[page.Slot] = true;
        }
        var pages = new Dictionary<Address, Page>(keys.Length);
        List<Page> missing = [];
        int slot = 0;
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            if (reusable == null || !reusable.TryGetValue(key, out var page))
            {
                while (used[slot]) slot++;
                page = new Page(key, slot++);
                missing.Add(page);
            }
            pages.Add(key, page);
        }
        Parallel.ForEach(missing, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
        }, page => sampler.Fill(page, token));
        List<Page> dirty = new(missing.Count);
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            var original = pages[key];
            var current = Stitch(original, pages, fresh: !used[original.Slot]);
            pages[key] = current;
            if (current != original || !used[current.Slot]) dirty.Add(current);
        }
        return new(request, sampler, pages, missing.Count, [.. dirty]);
    }

    private void Commit(Batch batch)
    {
        if (_resident is not { } last || last.Content != batch.Key.Content ||
            last.Layout.Clipmap != batch.Key.Layout.Clipmap || last.Layout.Lod != batch.Key.Layout.Lod)
            _visibility.Clear();
        Evicted += _pages.Count - (batch.Pages.Count - batch.NewCount);
        _pages = batch.Pages;
        _resident = batch.Key;
        _sampler = batch.Sampler;
        Array.Fill(Table, new Vector4(-1));
        LoadedTiles = InvalidTiles = 0;
        foreach (var (address, page) in _pages)
        {
            Table[address.VirtualId] = new(page.Slot, address.X, address.Z, address.Level);
            if (page.Authored) LoadedTiles++;
            if (page.Unavailable) InvalidTiles++;
        }
        int failures = batch.DirtyPages.Count(p => p.Unavailable);
        if (failures > 0) Console.Error.WriteLine($"[Terrain] Ignored {failures} invalid or unreadable height tiles. Using fallback heights.");
        foreach (var page in batch.DirtyPages)
        {
            Dirty[DirtyCount++] = Table[page.Key.VirtualId];
            _changes.Add((page.Slot, page.Texels));
        }
    }

    private void Rebuild(Vector3 eye, (int X, int Y, int Z) cluster, Settings settings)
    {
        Items.Clear();
        HiddenCells = 0;
        HashSet<Address>? hidden = null;
        var view = (cluster, _resident.GetValueOrDefault().Layout);
        if (settings.Pvs && _pending == null && !_visibility.TryGetValue(view, out hidden))
        {
            var observer = new Vector3(cluster.X * 8 + 4, cluster.Y * 8 + 8, cluster.Z * 8 + 4);
            hidden = [];
            foreach (var page in _pages.Values)
                if (page.Props.Count > 0 && !PotentiallyVisible(observer, page)) hidden.Add(page.Key);
            if (_visibility.Count >= 64) _visibility.Remove(_visibility.Keys.First());
            _visibility.Add(view, hidden);
            VisibilityBuilds++;
        }
        int ordinal = 0;
        foreach (var (key, page) in _pages)
        {
            float size = key.Size;
            var center = new Vector3(key.Corner.X + size * 0.5f, (page.Low + page.High) * 0.5f, key.Corner.Y + size * 0.5f);
            float radius = MathF.Sqrt(size * size * 0.5f + MathF.Pow((page.High - page.Low) * 0.5f, 2));
            bool excluded = hidden?.Contains(key) == true;
            int address = settings.VirtualTexture ? key.VirtualId : page.Slot;
            // Ground ignores the alpha channel. Its dense ordinal tracks source order even
            // when props are interleaved or a virtual page changes physical slots.
            Items.Add(new(new(center - Origin, radius + size * 0.12f),
                new(size, key.Level, address, (int)Kind.Ground), new(excluded ? 0 : 1, page.Authored ? 1 : 0, 1, ordinal++)));
            if (page.Props.Count == 0) continue;
            if (excluded) HiddenCells++;
            foreach (var prop in page.Props)
            {
                var type = (Kind)prop.Shape.W;
                if (type is Kind.Pine or Kind.Impostor && (!settings.Foliage || prop.Color.W >= settings.TreeDensity)) continue;
                if (type == Kind.Grass && (!settings.Grass || prop.Color.W >= settings.GrassDensity)) continue;
                if (Items.Count >= MaxObjects - Capacity - 1) break;
                var bounds = prop.Bounds - new Vector4(Origin, 0);
                if (excluded) bounds.W = -bounds.W;
                Items.Add(prop with { Bounds = bounds });
            }
        }
        if (settings.Beacon && Vector3.Distance(eye, Beacon) < 2000)
            Items.Add(new(new(Beacon + Vector3.UnitY * 6 - Origin, 18), new(1, 0, 0, (int)Kind.Building), Vector4.One));
    }

    internal bool TryHeight(Vector2 point, out float height)
    {
        for (int level = 0; level < Levels; level++)
        {
            var key = TerrainLayout.Locate(point, level);
            if (!_pages.TryGetValue(key, out var page)) continue;
            var local = Vector2.Clamp((point - key.Corner) * (Cells / (float)key.Size), Vector2.Zero, new(Cells));
            height = Sample(page.Texels, local.X, local.Y);
            return true;
        }
        height = 0;
        return false;
    }

    private bool AboveTerrain(Vector3 eye) => TryHeight(new(eye.X, eye.Z), out float ground) && eye.Y > ground;

    // A single cross section must block the entire frustum from the 8 m observer cell
    // to the union of all prop bounds. A few blocked sample rays would not prove this.
    private bool PotentiallyVisible(Vector3 eye, Page page)
    {
        var center = page.Key.Corner + new Vector2(page.Key.Size * 0.5f);
        var observer = new Vector2(eye.X, eye.Z);
        if (Vector2.Distance(observer, center) < 40) return true;
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        float top = float.MinValue;
        foreach (var prop in page.Props)
        {
            var b = prop.Bounds;
            var point = new Vector2(b.X, b.Z);
            min = Vector2.Min(min, point - new Vector2(b.W));
            max = Vector2.Max(max, point + new Vector2(b.W));
            top = Math.Max(top, b.Y + b.W);
        }
        for (int i = 1; i < 16; i++)
        {
            float t = i / 16f;
            var lo = Vector2.Lerp(observer - new Vector2(4), min, t);
            var hi = Vector2.Lerp(observer + new Vector2(4), max, t);
            float limit = float.Lerp(eye.Y, top, t) + 0.05f;
            if (Covered(lo, hi, limit)) return false;
        }
        return true;
    }

    private bool Covered(Vector2 lo, Vector2 hi, float limit)
    {
        for (int level = 0; level < Levels; level++)
        {
            var a = TerrainLayout.Locate(lo, level);
            var b = TerrainLayout.Locate(hi, level);
            if (b.X - a.X > 3 || b.Z - a.Z > 3 || !_pages.ContainsKey(a)) continue;
            for (int z = a.Z; z <= b.Z; z++)
            for (int x = a.X; x <= b.X; x++)
            {
                var key = new Address(x, z, level);
                if (!_pages.TryGetValue(key, out var tile) || tile.High <= limit) return false;
                if (tile.Low > limit) continue;
                float scale = Cells / (float)key.Size;
                var first = Vector2.Max(Vector2.Zero, (lo - key.Corner) * scale);
                var last = Vector2.Min(new(Cells), (hi - key.Corner) * scale);
                int right = (int)MathF.Ceiling(last.X), bottom = (int)MathF.Ceiling(last.Y);
                for (int j = (int)first.Y; j <= bottom; j++)
                for (int i = (int)first.X; i <= right; i++)
                    if (tile.Texels[j * Side + i].X <= limit) return false;
            }
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        _disposed = true;
        if (_pending is not { } pending) return;
        _pending = null;
        pending.Stop.Cancel();
        try { pending.Task.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (pending.Stop.IsCancellationRequested) { }
        finally { pending.Stop.Dispose(); }
    }
}
