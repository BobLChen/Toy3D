using System.Numerics;
using System.Text.Json.Nodes;
using Silk.NET.Input;
using Starfall;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;
using Button = Starfall.Button;

using var temp = new TestDirectory();
Measure("Rank compression, pair order and all directions", Lines);
Measure("Swap, undo, win, continue, rescue and loss", Outcomes);
Measure("Random play, persistence and damage rejection", () => Saves(temp.Root));
Measure("Cue envelopes and PCM wave headers", Tones);
if (OperatingSystem.IsWindows()) Measure("Keyboard, queued slides, drag and modal controls", Input);
if (args.Contains("--gpu")) Measure("Vulkan glyph contrast, motion and dialogs", GpuCases.Run);

static Game Make(byte[] cells, int energy = 0) => new(new Turn(cells, 2, energy, 0, 0, 12345, false));

static void Lines()
{
    foreach (var direction in Enum.GetValues<Direction>())
    for (int line = 0; line < 4; ++line)
    for (int code = 1; code < 625; ++code)
    {
        int Index(int i) => direction switch
        {
            Direction.Left => 4 * line + i, Direction.Right => 4 * line + 3 - i,
            Direction.Up => 4 * i + line, _ => 4 * (3 - i) + line
        };
        // Reference model pushes each incoming rank onto a stack. A negative entry
        // denotes that the receiving tile has already merged in this move.
        int digits = code;
        var cells = new byte[16];
        var result = new List<int>();
        long expectedScore = 0;
        int pieces = 0, pairs = 0;
        for (int i = 0; i < 4; ++i)
        {
            int rank = digits % 5;
            digits /= 5;
            if (rank == 0) continue;
            ++pieces;
            cells[Index(i)] = (byte)rank;
            if (result.Count > 0 && result[^1] == rank)
            {
                result[^1] = -(rank + 1);
                expectedScore += 2 << rank;
                pairs++;
            }
            else result.Add(rank);
        }
        var expected = new byte[16];
        for (int i = 0; i < result.Count; ++i) expected[Index(i)] = (byte)Math.Abs(result[i]);
        var game = Make(cells);
        var original = game.Current;
        var outcome = game.Slide(direction);
        if (cells.SequenceEqual(expected))
        {
            Check(outcome == null && game.Current == original && !game.Dirty && !game.CanUndo);
            continue;
        }
        Check(outcome != null);
        Check(outcome!.Points == expectedScore && game.Current.Score == expectedScore);
        Check(outcome.Merges.Length == pairs && outcome.Pieces.Length == pieces);
        Check(outcome.Pieces.DistinctBy(p => p.From).Count() == pieces);
        Check(outcome.Pieces.All(p => cells[p.From] == p.Rank && expected[p.To] > 0));
        Check(expected[outcome.Spawn] == 0 && game.Current.Moves == 1);
        expected[outcome.Spawn] = original.Next;
        Check(expected.SequenceEqual(game.Current.Cells));
        Check(game.Current.Energy == Math.Max(0, pairs - 1));
        Check(game.Undo() && game.Current == original && !game.CanUndo);
        Check(game.Slide(direction)!.Spawn == outcome.Spawn && expected.SequenceEqual(game.Current.Cells));
    }
}

static void Outcomes()
{
    var game = Make(Enumerable.Repeat((byte)1, 16).ToArray());
    var move = game.Slide(Direction.Left)!;
    Check(move.Merges.Length == 8 && game.Charged && game.Current.Score == 32);
    Check(game.Swap(0, 0) == null && game.Swap(-1, 0) == null && game.Swap(0, 1) == null);
    var before = game.Current;
    int free = Array.IndexOf(before.Cells, (byte)0);
    Check(game.Swap(free, 0) is { Spawn: -1 } && !game.Charged);
    Check(game.Current.Cells[free] == 2 && game.Current.Cells[0] == 0 && game.Current.Seed == before.Seed);
    Check(game.Undo() && game.Current == before && game.Charged);
    Check(game.Undo() && !game.Charged && game.Best == 32 && game.Current.Score == 0);
    Check(game.Swap(0, 1) == null);
    byte[] blocked = [1,2,1,2, 2,1,2,1, 1,2,1,2, 2,1,2,1];
    var loss = Make(blocked);
    Check(loss.Lost && Enum.GetValues<Direction>().All(d => loss.Slide(d) == null));
    var rescue = Make(blocked, Game.Capacity);
    Check(!rescue.Lost && rescue.Stuck && rescue.Swap(0, 1) != null);
    Check(!rescue.Stuck && !rescue.Charged && rescue.Slide(Direction.Up) != null);
    var winner = Make([10,0,10,0, 0,0,0,0, 0,0,0,0, 0,0,0,0]);
    Check(winner.Slide(Direction.Left)!.Points == 2048 && winner.Won && winner.Peak == Game.Goal);
    Check(winner.Slide(Direction.Right) == null);
    winner.Continue();
    Check(!winner.Won && winner.Slide(Direction.Down) != null);
    winner.Restart(0);
    Check(winner.Best == 2048 && winner.Current.Score == 0 && !winner.CanUndo && !winner.Won);
}

static void Saves(string root)
{
    var path = Path.Combine(root, "game.json");
    var random = new Random(2819);
    int advanced = 0;
    for (uint seed = 1; seed <= 80; ++seed)
    {
        var game = new Game(seed);
        Check(game.Current.Cells.Count(x => x != 0) == 5);
        for (int step = 0; step < 600 && !game.Lost; step++)
        {
            if (game.Won) game.Continue();
            if (game.Stuck)
            {
                int other = Array.FindIndex(game.Current.Cells, b => b != game.Current.Cells[0]);
                Check(game.Swap(0, other) != null);
                continue;
            }
            var prior = game.Current;
            var direction = (Direction)random.Next(4);
            var result = game.Slide(direction);
            if (result == null) { Check(prior == game.Current); continue; }
            advanced++;
            static long Total(Turn t) => t.Cells.Sum(x => x == 0 ? 0 : 1L << x);
            Check(Total(game.Current) == Total(prior) + (1 << prior.Next));
            Check(game.Current.Next is 1 or 2 or 3 && game.Best >= game.Current.Score);
            Check(prior.Cells.Count(x => x != 0) + 1 - result.Merges.Length == game.Current.Cells.Count(x => x != 0));
        }
        game.ToggleSound();
        game.Store(path);
        var loaded = Game.Load(path);
        Check(!loaded.Dirty && loaded.Muted && loaded.Best == game.Best);
        int depth = 0;
        do
        {
            var a = loaded.Current;
            var b = game.Current;
            Check((a with { Cells = b.Cells }) == b && a.Cells.SequenceEqual(b.Cells));
            Check(loaded.CanUndo == game.CanUndo);
            if (!game.CanUndo) break;
            Check(game.Undo() && loaded.Undo());
            depth++;
        } while (depth <= 32);
        Check(depth == 32);
    }
    Check(advanced > 5000);
    Console.WriteLine($"[Starfall] {advanced} valid random slides across 80 seeds");
    var json = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
    string broken = Path.Combine(root, "broken.json");
    foreach (string property in new[] { "Cells", "Next", "Energy", "Score", "Seed" })
    {
        var invalid = json.DeepClone();
        var board = invalid["Board"]!;
        if (property == "Cells") board[property] = "AA==";
        else board[property] = property switch { "Energy" => 4, "Next" => 8, "Score" => -1, _ => 0 };
        File.WriteAllText(broken, invalid.ToJsonString());
        Reject<InvalidDataException>(() => Game.Load(broken));
    }
    json["History"]![0] = null;
    File.WriteAllText(broken, json.ToJsonString());
    Reject<InvalidDataException>(() => Game.Load(broken));
    File.WriteAllBytes(broken, new byte[32 * 1024 + 1]);
    Reject<InvalidDataException>(() => Game.Load(broken));
}

static void Tones()
{
    foreach (Cue cue in Enum.GetValues<Cue>())
    {
        var bytes = Chimes.Make(cue, 3);
        Check(bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Check(BitConverter.ToInt32(bytes, 40) == bytes.Length - 44 && BitConverter.ToInt32(bytes, 24) == 24000);
        int peak = 0;
        for (int i = 44; i < bytes.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(bytes, i)));
        Check(peak is > 1000 and < 16000);
        Check(Math.Abs((int)BitConverter.ToInt16(bytes, bytes.Length - 2)) < 30);
    }
}

static void Input()
{
    using var assets = new AssetManager();
    using var frame = new SceneFrame(assets);
    using var world = new SceneWorld();
    var game = Make(Enumerable.Repeat((byte)1, 16).ToArray());
    var session = new Session(game);
    using var view = new GameView(session);
    foreach (var (w, h) in new[] { (1280, 800), (600, 880), (3840, 2160) })
    {
        void Draw()
        {
            frame.Build(world, (float)w / h);
            view.Draw(frame, w, h);
        }
        void Click(Vector2 p) { session.Down(p); session.Release(p); Draw(); }
        void Press(Button action) => Click(session.Buttons.Single(b => b.Action == action).Area.Center);
        Draw();
        Check(frame.Overlays.Count == 1 && frame.Overlays[0].Mesh.Batches.Length <= 3);
        var board = session.Layout.Board;
        session.Down(board.Center);
        session.Release(board.Center + new Vector2(3, 2));
        Check(game.Current.Moves == 0);
        session.Down(board.Center);
        session.Release(board.Center - Vector2.UnitX * 520);
        session.Tick(.5f);
        Check(game.Charged && game.Current.Moves == 1);
        Press(Button.Swap);
        Check(session.Selecting);
        Click(session.Layout.Cell(0).Center);
        Click(session.Layout.Cell(Array.IndexOf(game.Current.Cells, (byte)0)).Center);
        Check(!game.Charged && !session.Selecting && game.Current.Moves == 2);
        Press(Button.Undo);
        Check(game.Charged);
        Press(Button.Help);
        session.KeyDown(Key.Right);
        Check(session.Modal == Popup.Help && game.Current.Moves == 1);
        Press(Button.Accept);
        Press(Button.New);
        Check(session.Modal == Popup.Restart);
        Press(Button.Back);
        Check(session.Modal == Popup.None && game.Current.Moves == 1);
        Press(Button.Sound);
        Check(game.Muted);
        Press(Button.Sound);
        session.KeyDown(Key.Z);
        Check(game.Current.Moves == 0);
        session.KeyDown(Key.D);
        session.KeyDown(Key.A);
        session.Tick(.2f);
        Check(game.Current.Moves == 2);
        Check(game.Undo() && game.Undo());
        session.Tick(.6f);
    }
    session.KeyDown(Key.R);
    session.KeyDown(Key.Enter);
    Check(game.Current.Moves == 0 && !game.CanUndo && game.Current.Cells.Count(x => x != 0) == 5);
}
