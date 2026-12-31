using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Scenes;
using Toy3D.Core.Geometry;

namespace WestLake;

internal readonly record struct Cell(int X, int Y, int Z)
{
    public Vector3 Position => new(X, Y, Z);
    public int Index => Lake.Index(X, Y, Z);
    public static Cell From(int index) => new(index % Lake.Width, index / Lake.Plane, index / Lake.Width % Lake.Depth);
}

internal readonly record struct Target(Cell Block, Cell Adjacent);
internal readonly record struct Lookout(string Name, Vector3 Position, Vector3 Aim);
internal readonly record struct Controls(float Right, float Forward, bool Up, bool Down, bool Fast);

internal enum LakeTime { Afternoon, Sunset, Night, Morning }

internal sealed class Explorer
{
    public static readonly Lookout[] Spots =
    [
        new("断桥", new(449.5f, 28.5f, 314.5f), new(416, 21, 281)),
        new("白堤", new(346, 20, 377), new(373, 18, 341)),
        new("碑亭水榭", new(412.5f, 25, 194.5f), new(441, 22, 214)),
        new("保俶塔", new(109.5f, 99, 66.5f), new(65, 97, 12)),
    ];
    public static readonly Tile[] Belt = [Tile.Path, Tile.Trunk, Tile.Wood, Tile.Ivory, Tile.Roof, Tile.Red, Tile.Willow, Tile.Peach, Tile.Lantern];
    public static readonly string[] Names = ["空气","湖水","草地","泥土","岩石","青砖","细沙","树叶","松叶","桃花",
        "柳叶","原木","木板","石板","花岗石","白石","黛瓦","朱漆","鎏金","宫灯","路面","琉璃","红砖","粉墙",
        "荷叶","鲜花","芦草","陶土","深色木","青铜","基岩","积雪","砂砾","青苔","白绒"];
    public readonly Lake World;
    public readonly Tile[] Slots = [.. Belt];
    public readonly Dictionary<int, Tile> Edits = [];
    private readonly Stack<(int Index, Tile Prior)> _undo = [];
    private readonly Dictionary<int, Tile> _original = [];
    private const float EyeHeight = 1.62f, Radius = 0.28f;
    private const int Limit = 20000;
    private float _fall, _jumpBuffer;
    public Vector3 Eye { get; private set; }
    public float Yaw { get; private set; }
    public float Pitch { get; private set; }
    public int Selected, Visits;
    public bool Flying = true, Dirty;
    public LakeTime Period { get; set; }
    public Weather Conditions { get; set; }
    public bool Snow
    {
        get => Conditions == Weather.Snow;
        set => Conditions = value ? Weather.Snow : Weather.Clear;
    }
    public bool Evening
    {
        get => Period is LakeTime.Sunset or LakeTime.Night;
        set => Period = value ? LakeTime.Sunset : LakeTime.Afternoon;
    }
    public int Nearest { get; private set; }
    public string Message { get; private set; } = "";
    public float MessageTime { get; private set; }
    public event Action<Cell>? Changed;
    public Vector3 Forward => new(MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch), -MathF.Cos(Yaw) * MathF.Cos(Pitch));
    public bool Swimming => !Flying && Eye.Y < Lake.Sea + 2 && World.Get((int)Eye.X, Lake.Sea, (int)Eye.Z) == Tile.Water;
    public int Collected => BitOperations.PopCount((uint)Visits);
    public Explorer(Lake world)
    {
        World = world;
        Travel(0);
        Dirty = false;
    }

    public CameraView Camera(float aspect, bool zoom, Vector3 origin = default) =>
        new(Matrix4x4.CreateWorld(Eye - origin, Forward, Vector3.UnitY), aspect, 0.15f, 1400, float.DegreesToRadians(zoom ? 28 : 67));

    public void Notify(string text)
    {
        Message = text;
        MessageTime = 2.4f;
    }

    public void Travel(int spot)
    {
        Nearest = spot;
        Travel(Spots[spot]);
    }

    internal void Travel(Lookout view)
    {
        Flying = true;
        Eye = view.Position;
        while (Collides(Eye) && Eye.Y < Lake.Height - 2) Eye += Vector3.UnitY;
        Aim(view.Aim);
        _fall = _jumpBuffer = 0;
    }

    public void LandOnBridge()
    {
        int y = World.Surface(394, 310);
        if (y < 0 || Collides(new(394.5f, y + 1.001f + EyeHeight, 310.5f))) { Travel(0); return; }
        Eye = new(394.5f, y + 1.001f + EyeHeight, 310.5f);
        Aim(new(435, 22, 255));
        _fall = _jumpBuffer = 0;
        Flying = false;
    }

    public void Aim(Vector3 point)
    {
        var d = Vector3.Normalize(point - Eye);
        Yaw = MathF.Atan2(d.X, -d.Z);
        Pitch = Math.Clamp(MathF.Asin(d.Y), -1.56f, 1.56f);
        Dirty = true;
    }

    public void Turn(float yaw, float pitch)
    {
        if (!float.IsFinite(yaw + pitch)) return;
        Yaw = MathF.IEEERemainder(Yaw + yaw, MathF.Tau);
        Pitch = Math.Clamp(Pitch + pitch, -1.56f, 1.56f);
        Dirty = true;
    }

    public void Jump() => _jumpBuffer = 0.16f;
    public void ToggleFlight()
    {
        Flying = !Flying;
        _fall = _jumpBuffer = 0;
        Dirty = true;
        Notify(Flying ? "飞行模式   ·   空格上升   Ctrl 下降" : "步行模式   ·   空格跳跃或浮出水面");
    }

    public void Step(Controls keys, float dt)
    {
        if (!(dt > 0 && dt <= 0.25f)) return;
        MessageTime = Math.Max(0, MessageTime - dt);
        var before = Eye;
        var move = new Vector3(MathF.Sin(Yaw), 0, -MathF.Cos(Yaw)) * keys.Forward +
            new Vector3(MathF.Cos(Yaw), 0, MathF.Sin(Yaw)) * keys.Right;
        bool swim = Swimming;
        if (move.LengthSquared() > 1) move = Vector3.Normalize(move);
        move *= Flying ? keys.Fast ? 39 : 12 : swim ? 4 : keys.Fast ? 8.4f : 5;
        if (Flying) _fall = ((keys.Up ? 1 : 0) - (keys.Down ? 1 : 0)) * (keys.Fast ? 22 : 9);
        else if (swim)
        {
            _fall = keys.Up ? 6 : keys.Down ? -3 : Math.Clamp((Lake.Sea + 1.5f - Eye.Y) * 7, -3, 4);
        }
        else
        {
            if (_jumpBuffer > 0 && Collides(Eye - new Vector3(0, 0.06f, 0)))
            {
                _fall = 8.2f;
                _jumpBuffer = 0;
            }
            _fall = Math.Max(-35, _fall - 24 * dt);
        }
        _jumpBuffer = Math.Max(0, _jumpBuffer - dt);
        move.Y = _fall;
        int slices = Math.Max(1, (int)MathF.Ceiling(move.Length() * dt / 0.16f));
        move *= dt / slices;
        for (int i = 0; i < slices; i++)
        {
            Move(new(move.X, 0, 0), !Flying && (swim || _fall <= 0));
            Move(new(0, 0, move.Z), !Flying && (swim || _fall <= 0));
            if (move.Y != 0 && !Move(new(0, move.Y, 0), false))
            {
                float sign = MathF.Sign(move.Y);
                float y = sign < 0 ? MathF.Floor(Eye.Y - EyeHeight) + EyeHeight + 0.001f : MathF.Ceiling(Eye.Y + 0.18f) - 0.181f;
                var next = Eye with { Y = y };
                if (Math.Abs(y - Eye.Y) < 0.17f && !Collides(next)) Eye = next;
                _fall = 0;
                move.Y = 0;
            }
        }
        if (Eye != before) Dirty = true;
        float closest = float.MaxValue;
        for (int i = 0; i < Spots.Length; ++i)
        {
            float distance = Vector3.Distance(Spots[i].Aim, Eye);
            if (distance < closest) { closest = distance; Nearest = i; }
            if (distance > (i == 3 ? 26 : 16) || (Visits & (1 << i)) != 0) continue;
            Visits |= 1 << i;
            Notify(Collected == Spots.Length ? "西湖四景已集齐   ·   继续自由建造" : $"已到访  {Spots[i].Name}    {Collected} / {Spots.Length}");
            Dirty = true;
        }
    }

    private bool Move(Vector3 offset, bool climb)
    {
        if (offset == default) return true;
        var next = Eye + offset;
        if (!Collides(next)) { Eye = next; return true; }
        if (!climb || Collides(Eye + Vector3.UnitY) || Collides(next + Vector3.UnitY) ||
            !Collides(Eye - Vector3.UnitY * 0.08f) && !Swimming) return false;
        Eye = next + Vector3.UnitY;
        return true;
    }

    public bool Collides(Vector3 eye)
    {
        if (!(eye.X >= Radius && eye.Z >= Radius && eye.X < Lake.Width - Radius && eye.Z < Lake.Depth - Radius &&
            eye.Y >= EyeHeight + 1 && eye.Y < Lake.Height - 0.18f)) return true;
        for (int z = (int)(eye.Z - Radius); z <= (int)(eye.Z + Radius); z++)
        for (int x = (int)(eye.X - Radius); x <= (int)(eye.X + Radius); x++)
        for (int y = (int)(eye.Y - EyeHeight); y <= (int)(eye.Y + 0.18f); y++)
            if (Lake.Solid(World.Get(x, y, z))) return true;
        return false;
    }

    public Target? Pick() => Trace(World, Eye, Forward, 8);
    public static Target? Trace(Lake lake, Vector3 origin, Vector3 ray, float reach)
    {
        if (!float.IsFinite(origin.LengthSquared()) || !float.IsFinite(ray.LengthSquared()) || ray.LengthSquared() <= 0 ||
            !(reach > 0 && reach <= 64)) return null;
        ray = Vector3.Normalize(ray);
        int x = (int)MathF.Floor(origin.X), y = (int)MathF.Floor(origin.Y), z = (int)MathF.Floor(origin.Z);
        static float First(float p, float d, int cell) => d == 0 ? float.PositiveInfinity : (cell + (d > 0 ? 1 : 0) - p) / d;
        var next = new Vector3(First(origin.X, ray.X, x), First(origin.Y, ray.Y, y), First(origin.Z, ray.Z, z));
        var delta = Vector3.Abs(Vector3.One / ray);
        float t = 0;
        Cell last = new(x, y, z);
        while (t <= reach && Lake.Contains(x, y, z))
        {
            if (lake.Get(x, y, z) is not (Tile.Air or Tile.Water)) return new(new(x, y, z), last);
            last = new(x, y, z);
            if (next.X <= next.Y && next.X <= next.Z) { t = next.X; next.X += delta.X; x += Math.Sign(ray.X); }
            else if (next.Y <= next.Z) { t = next.Y; next.Y += delta.Y; y += Math.Sign(ray.Y); }
            else { t = next.Z; next.Z += delta.Z; z += Math.Sign(ray.Z); }
        }
        return null;
    }

    public bool Use(int action)
    {
        if (Pick() is not { } hit) return false;
        var kind = (Tile)World.Blocks[hit.Block.Index];
        if (action == 2)
        {
            if (kind == Tile.Bedrock) return false;
            Slots[Selected] = kind;
            Dirty = true;
            Notify($"已选取  {Names[(int)kind]}");
            return true;
        }
        bool place = action == 1;
        if (!place && kind == Tile.Bedrock || place && hit.Block == hit.Adjacent) return false;
        Cell cell = place ? hit.Adjacent : hit.Block;
        Tile tile = place ? Slots[Selected] : Tile.Air;
        if (!place && cell.Y <= Lake.Sea)
            foreach (var d in Directions)
                if (World.Get(cell.X + d.X, cell.Y + d.Y, cell.Z + d.Z) == Tile.Water) { tile = Tile.Water; break; }
        var old = (Tile)World.Blocks[cell.Index];
        if (!Edit(cell.Index, tile)) return false;
        _undo.Push((cell.Index, old));
        return true;
    }
    private static readonly Cell[] Directions = [new(1,0,0),new(-1,0,0),new(0,0,1),new(0,0,-1),new(0,1,0)];

    private bool Edit(int index, Tile tile)
    {
        if (Edits.Count >= Limit && !Edits.ContainsKey(index)) { Notify("已达到本存档的改动上限"); return false; }
        var old = (Tile)World.Blocks[index];
        if (old == tile) return false;
        World.Blocks[index] = (byte)tile;
        if (Lake.Solid(tile) && Collides(Eye))
        {
            World.Blocks[index] = (byte)old;
            Notify("请给自己留出空间");
            return false;
        }
        _original.TryAdd(index, old);
        if (_original[index] == tile) { Edits.Remove(index); _original.Remove(index); }
        else Edits[index] = tile;
        Dirty = true;
        Changed?.Invoke(Cell.From(index));
        return true;
    }

    public void Undo()
    {
        if (_undo.TryPeek(out var edit) && Edit(edit.Index, edit.Prior))
        {
            _undo.Pop();
            Notify("已撤销上一次修改");
        }
    }

    private sealed record Save(int Version, float X, float Y, float Z, float Yaw, float Pitch, bool Flight, bool Snow,
        bool Evening, int Visits, int Selected, Tile[] Slots, Dictionary<int, Tile> Changes, LakeTime? Period = null, bool Rain = false);

    public void Store(string file)
    {
        var record = new Save(1, Eye.X, Eye.Y, Eye.Z, Yaw, Pitch, Flying, Snow, Evening, Visits, Selected, Slots, Edits,
            Period, Conditions == Weather.Rain);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        ProjectPaths.WriteAtomic(file, JsonSerializer.SerializeToUtf8Bytes(record));
        Dirty = false;
    }

    public void Restore(string file)
    {
        var s = JsonSerializer.Deserialize<Save>(ProjectPaths.ReadBytes(file, 1048576));
        if (s is not { Version: 1, Slots.Length: 9, Visits: >= 0 and <= 15, Selected: >= 0 and < 9, Changes.Count: <= Limit } ||
            s.Period is { } period && !Enum.IsDefined(period) || s.Rain && s.Snow ||
            s.Slots.Any(t => !Valid(t, false)) || !float.IsFinite(s.Yaw) || !(Math.Abs(s.Pitch) <= 1.56f) ||
            s.Changes.Any(e => (uint)e.Key >= World.Blocks.Length || e.Key < Lake.Plane || !Valid(e.Value, true)) ||
            _original.Count != 0) throw new InvalidDataException("Invalid lake save.");
        foreach (var (i, value) in s.Changes)
        {
            _original[i] = (Tile)World.Blocks[i];
            World.Blocks[i] = (byte)value;
        }
        var eye = new Vector3(s.X, s.Y, s.Z);
        if (Collides(eye))
        {
            foreach (var (i, tile) in _original) World.Blocks[i] = (byte)tile;
            _original.Clear();
            throw new InvalidDataException("Unsafe saved camera.");
        }
        foreach (var e in s.Changes) Edits.Add(e.Key, e.Value);
        s.Slots.CopyTo(Slots, 0);
        (Eye, Yaw, Pitch, Flying, Snow, Evening, Visits, Selected) = (eye, s.Yaw, s.Pitch, s.Flight, s.Snow, s.Evening, s.Visits, s.Selected);
        if (s.Period.HasValue) Period = s.Period.Value;
        if (s.Rain) Conditions = Weather.Rain;
        Dirty = false;
        static bool Valid(Tile t, bool liquid) => t <= Tile.Cloud && t != Tile.Bedrock && (liquid || t > Tile.Water);
    }
}
