using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Starfall;
using static Tests;

internal static class EndlessCases
{
    internal static void Run(string root)
    {
        var path = Path.Combine(root, "endless.json");
        var start = new Game(new Turn([1024,1024,1024,1024, 0,0,0,0, 0,0,0,0, 0,0,0,0], 2, 0, 0, 0, 789, false));
        Check(start.Slide(Direction.Left)!.Points == 4096 && start.Won);
        start.Continue();
        Check(start.Target == 4096 && start.Slide(Direction.Left)!.Points == 4096);
        Check(!start.Won && start.Peak == 4096 && start.Target == 8192);
        Check(start.Undo() && start.Current.Continued && start.Target == 4096);

        // If the preview at the time of a promotion was a 2, supply a matching 2.
        // The following spawn tier then doubles without modifying old tiles.
        var step = new Game(new Turn([2048,2048,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0], 2, 0, 0, 0, 123, true));
        var first = step.Slide(Direction.Left)!;
        Check(step.Current.Cells[first.Spawn] == 2 && step.Current.Next == 2);
        var second = step.Slide(Direction.Right)!;
        var next = step.Current.Next;
        Check(step.Current.Cells[second.Spawn] == 2 && (next == 4 || next == 8 || next == 16));
        Check(step.Undo() && step.Current.Next == 2);
        Check(step.Slide(Direction.Right)!.Spawn == second.Spawn && step.Current.Next == next);

        foreach (int power in new[] { 29, 30, 31, 62, 63, 64, 127, 128, 255, 256, 1024, 4096, 65536, 1_000_000 })
        {
            var n = BigInteger.One << power;
            var score = (BigInteger.One << 150) + 19;
            var moves = (BigInteger.One << 70) + 7;
            var old = new Turn([n,n,n,n, 0,0,0,0, 0,0,0,0, 0,0,0,0], n >> 9, 2, score, moves, 123, true);
            var game = new Game(old);
            var merged = game.Slide(Direction.Left)!;
            Check(merged.Points == 4 * n && merged.Merges.Length == 2 && merged.Pieces.All(p => p.Value == n));
            Check(game.Peak == n * 2 && game.Target == n * 4 && !game.Won && game.Charged);
            Check(game.Current.Cells[0] == 2 * n && game.Current.Cells[1] == 2 * n);
            Check(game.Current.Score == score + 4 * n && game.Best == game.Current.Score && game.Current.Moves == moves + 1);
            Check(game.Current.Cells[merged.Spawn] == old.Next && game.Current.Next >= old.Next && game.Current.Next <= 4 * old.Next);
            game.Store(path);
            var copy = Game.Load(path);
            Check(copy.Current.Cells.SequenceEqual(game.Current.Cells) && copy.Current.Next == game.Current.Next);
            Check(copy.Current.Score == game.Current.Score && copy.Best == game.Best && copy.Current.Moves == moves + 1);
            Check(copy.Undo() && copy.Current.Score == score && copy.Current.Moves == moves && copy.Best == game.Best);
            Check(copy.Slide(Direction.Left)!.Spawn == merged.Spawn && copy.Current.Next == game.Current.Next);
            Check(copy.Target == n * 4 && copy.Peak == n * 2);
        }

        // A full board with only one pair must remain playable above the original limit.
        var high = BigInteger.One << 300;
        var full = new Game(new Turn([high,high,2,4, 4,2,4,2, 2,4,2,4, 4,2,4,2], 2, 0, 0, 0, 123, true));
        Check(!full.Stuck && !full.Lost && full.Slide(Direction.Left)!.Points == high * 2);
        Check(NumberText.Tile(524288) == "524288" && NumberText.Tile(1048576) == "2²⁰");
        Check(NumberText.Tile(BigInteger.One << 123456) == "2¹²³⁴⁵⁶");
        Check(NumberText.Score(BigInteger.Pow(10, 1000)) == "1.00e1000");
        Check(NumberText.Score(BigInteger.One << 1_000_000) == "9.90e301029");
        Check(NumberText.Score(9_999_999_999) == "1.00e10");
        Console.WriteLine("[Starfall] Merged 2^1000000 into 2^1000001, saved, loaded, undid and replayed");
        History(path);
        Legacy(path);
    }

    private static void History(string path)
    {
        var n = BigInteger.One << 1_000_000;
        var game = new Game(new Turn([n,n,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0], n >> 9, 0, 0, 0, 123, true));
        var positions = new List<Turn> { game.Current };
        for (int i = 0; i < 32; i++)
        {
            bool moved = false;
            for (int attempt = 0; attempt < 4 && !moved; attempt++)
                moved = game.Slide((Direction)((i + attempt) % 4)) != null;
            Check(moved);
            positions.Add(game.Current);
        }
        game.Store(path);
        var loaded = Game.Load(path);
        for (int i = 32; i >= 0; i--)
        {
            var turn = positions[i];
            Check((loaded.Current with { Cells = turn.Cells }) == turn && loaded.Current.Cells.SequenceEqual(turn.Cells));
            Check(loaded.Undo() == (i > 0));
        }
        var json = JsonNode.Parse(File.ReadAllBytes(path))!;
        var values = json["Values"]!.AsArray();
        Check(values.Count == values.Select(v => v!.GetValue<string>()).Distinct().Count());
        Console.WriteLine($"[Starfall] Full 32-step history at 2^1000000: {values.Count} unique large integers, " +
            $"{new FileInfo(path).Length / 1024.0:F1} KB");
        json["Board"]!["Cells"]![0] = long.MinValue;
        File.WriteAllText(path, json.ToJsonString());
        Reject<InvalidDataException>(() => Game.Load(path));
    }

    private static void Legacy(string path)
    {
        var previous = new { Cells = new byte[] { 30,29,29,0, 0,0,0,0, 0,0,0,0, 0,0,0,0 }, Next = 1,
            Energy = 1, Score = 997L, Moves = 60, Seed = 123u, Continued = true };
        var current = previous with { Cells = new byte[] { 30,30,0,0, 0,0,0,0, 0,0,0,0, 2,0,0,0 },
            Next = 2, Score = 997L + (1L << 30), Moves = 61 };
        var old = new { Version = 1, Board = current, History = new[] { previous }, Best = current.Score + 5, Muted = true };
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(old));
        var game = Game.Load(path);
        Check(game.Current.Cells[0] == 1073741824 && game.Current.Next == 4 && game.Current.Moves == 61);
        Check(game.Best == old.Best && game.Muted && game.Current.Continued && game.Current.Energy == 1);
        Check(game.Slide(Direction.Left)!.Points == 2147483648L);
        game.Store(path);
        var upgraded = Game.Load(path);
        Check(upgraded.Peak == 2147483648L && upgraded.Undo() && upgraded.Undo());
        Check(upgraded.Current.Score == 997 && upgraded.Current.Next == 2 && upgraded.Current.Cells[1] == 536870912);
        var json = JsonNode.Parse(File.ReadAllBytes(path))!;
        Check(json["Version"]!.GetValue<int>() == 2);
        json["Board"]!["Cells"]![0] = 7;
        File.WriteAllText(path, json.ToJsonString());
        Reject<InvalidDataException>(() => Game.Load(path));
    }
}
