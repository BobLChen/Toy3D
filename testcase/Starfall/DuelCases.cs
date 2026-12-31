using System.Net;
using System.Net.Sockets;
using Silk.NET.Input;
using Starfall;
using static Tests;
using Button = Starfall.Button;

internal static class DuelCases
{
    private const string Route = "DDRLULULDUDDLDRUDRDUULLDLUDLULDURDRDDDLLUDUUUULDDRURLLDRLDUURRLUDDLRDURDLDLLLURLDLDRUDRDRLURUR";

    internal static void Run()
    {
        Check(!Duel.Private(IPAddress.Any) && !Duel.Private(IPAddress.IPv6Loopback));
        Check(!Duel.Private(IPAddress.Parse("203.0.113.2")) && Duel.Private(IPAddress.Parse("192.168.0.1")));
        Reject<ArgumentException>(() => new Duel(IPAddress.Any));
        Reject<ArgumentException>(() => new Duel(IPAddress.Loopback, 0));
        Reject<ArgumentException>(() => Duel.Request(new Listing(IPAddress.Loopback, 999)));
        Reject<ArgumentException>(() => Duel.Request(new Listing(IPAddress.Any, 1234)));
        using (var form = new Session(new Game(7)))
        {
            form.KeyDown(Key.L);
            Check(form.Modal == Popup.Lan);
            form.Activate(Button.Join);
            foreach (char c in "255.255.255.2559999") form.Type(c);
            form.KeyDown(Key.Tab);
            foreach (char c in "12345678") form.Type(c);
            form.KeyDown(Key.Enter);
            Check(form.Problem.Length > 0 && form.Match == null && form.Code == "123456");
            form.KeyDown(Key.Delete);
            Check(form.Address.Length == 0);
            form.KeyDown(Key.Escape);
            form.KeyDown(Key.Escape);
            Check(form.Modal == Popup.None);
        }

        using (var server = new Duel(IPAddress.Loopback, port: 0))
        {
            using (var raw = new TcpClient())
            {
                raw.Connect(server.Endpoint);
                raw.GetStream().Write(new byte[5]);
                server.Pump();
                Check(server.Phase == Phase.Waiting);
                raw.GetStream().Write(new byte[7]);
                server.Pump();
                Check(server.Phase == Phase.Waiting);
            }
            using var wrong = new Duel(IPAddress.Loopback, server.Code == 100000 ? 100001u : 100000u, server.Endpoint.Port);
            Check(SpinWait.SpinUntil(() =>
            {
                server.Pump();
                wrong.Pump();
                return wrong.Phase == Phase.Error;
            }, 3000));
            Check(server.Phase == Phase.Waiting && wrong.Message.Contains("房间码"));
        }

        using (var pair = new Pair(IPAddress.Loopback))
        {
            pair.Start();
            pair.Host.Activate(Button.Leave);
            pair.Host.Activate(Button.Accept);
            pair.Wait(() => pair.Guest.Match!.Phase == Phase.Result);
            Check(pair.Guest.Match!.Message.Contains("认输") && pair.Host.Match!.Phase == Phase.Result);
        }
        using (var pair = new Pair(IPAddress.Loopback))
        {
            pair.Start();
            pair.Guest.Dispose();
            Check(SpinWait.SpinUntil(() => { pair.Host.PumpDuel(); return pair.Host.Match!.Phase == Phase.Error; }, 3000));
            pair.Host.KeyDown(Key.Enter);
            Check(pair.Host.Match == null && pair.Host.Game == pair.Host.Solo);
        }
        Play(IPAddress.Loopback);
        var card = Duel.Addresses().FirstOrDefault(a => !IPAddress.IsLoopback(a));
        if (card != null)
        {
            using var pair = new Pair(card);
            pair.Start();
            pair.Round('L', 'R');
            Check(pair.Host.Match!.Rival!.Current.Cells.SequenceEqual(pair.Guest.Game.Current.Cells));
            Console.WriteLine("[Starfall] Two TCP endpoints on the same PC's private IPv4 interface exchanged inputs");
        }
    }

    internal static void Play(IPAddress address, Action<Session>? capture = null)
    {
        using var pair = new Pair(address);
        var solo = pair.Host.Game.Current;
        pair.Start();
        var host = pair.Host.Match!;
        var guest = pair.Guest.Match!;
        Check(host.Local!.Current.Cells.SequenceEqual(guest.Local!.Current.Cells));
        Check(host.Seconds == 180 && guest.Seconds == 180);
        for (int i = 0; i < Route.Length; i++)
        {
            pair.Round(Route[i], i is >= 22 and < 54 ? Route[i - 22] : null);
            if (i == 53)
            {
                Check(host.RivalLast != null && host.RivalAge < .55f && host.Rival!.Current.Moves == 32);
                capture?.Invoke(pair.Host);
            }
        }
        Check(host.Local.Current.Score == 1132 && host.Local.Charged && host.Local.Current.Moves == 94);
        pair.Host.KeyDown(Key.Z);
        pair.Host.KeyDown(Key.R);
        Check(host.Local.Current.Moves == 94 && pair.Host.Modal == Popup.None);
        Check(host.Swap(-1, 1) == null);
        int cell = Array.FindIndex(host.Local.Current.Cells, n => n != host.Local.Current.Cells[0]);
        Check(host.Swap(0, cell) != null);
        pair.Wait(() => guest.Rival!.Current.Moves == host.Local.Current.Moves);
        Check(host.Local.Current.Cells.SequenceEqual(guest.Rival!.Current.Cells));
        while (pair.Now < 183)
        {
            pair.Now = Math.Min(183, pair.Now + 1);
            pair.Pump();
            Thread.Sleep(1);
        }
        pair.Wait(() => host.Phase == Phase.Result && guest.Phase == Phase.Result);
        Check(host.Message == "你赢了！" && guest.Message == "对手获胜");
        Check(host.Slide(Direction.Left) == null && guest.Slide(Direction.Right) == null);
        pair.Host.KeyDown(Key.Enter);
        pair.Guest.KeyDown(Key.Enter);
        Check(pair.Host.Game.Current == solo && !pair.Host.Game.Dirty && pair.Host.Match == null);
        Console.WriteLine($"[Starfall] 180s simulated match: {host.Local.Current.Score} vs {guest.Local.Current.Score}, 95 host actions");
    }

    private sealed class Pair : IDisposable
    {
        internal readonly Session Host = new(new Game(444)), Guest = new(new Game(888));
        internal double Now;
        internal Pair(IPAddress address)
        {
            var server = new Duel(address, port: 0, clock: () => Now);
            Host.Attach(server);
            Guest.Attach(new Duel(address, server.Code, server.Endpoint.Port, () => Now));
        }

        internal void Pump() { Host.PumpDuel(); Guest.PumpDuel(); }

        internal void Wait(Func<bool> until)
        {
            Check(SpinWait.SpinUntil(() =>
            {
                Pump();
                if (Host.Match!.Phase == Phase.Error || Guest.Match!.Phase == Phase.Error)
                    throw new InvalidDataException(Host.Match.Message + Guest.Match!.Message);
                return until();
            }, 3000), "TCP peer did not advance");
        }

        internal void Start()
        {
            Wait(() => Host.Match!.Phase == Phase.Ready && Guest.Match!.Phase == Phase.Ready);
            Host.Match!.Begin(0x8a3762a9u);
            Wait(() => Guest.Match!.Phase == Phase.Countdown);
            Check(Host.Match.Slide(Direction.Down) == null && Guest.Match!.Slide(Direction.Left) == null);
            Now = 3;
            Pump();
            Check(Host.Match.Playing && Guest.Match!.Playing);
        }

        internal void Round(char h, char? g)
        {
            static Direction Move(char c) => c switch { 'U' => Direction.Up, 'L' => Direction.Left, 'R' => Direction.Right, _ => Direction.Down };
            Host.Move(Move(h));
            if (g.HasValue) Guest.Move(Move(g.Value));
            Now += .25;
            Host.Tick(.25f);
            Guest.Tick(.25f);
            Wait(() => Host.Match!.Rival!.Current.Moves == Guest.Game.Current.Moves &&
                Guest.Match!.Rival!.Current.Moves == Host.Game.Current.Moves);
            Check(Host.Match!.Rival!.Current.Cells.SequenceEqual(Guest.Game.Current.Cells));
            Check(Guest.Match!.Rival!.Current.Cells.SequenceEqual(Host.Game.Current.Cells));
            Check(Guest.Match.Rival.Current.Score == Host.Game.Current.Score && Host.Match.Rival.Current.Score == Guest.Game.Current.Score);
            Check(Host.Match.Rival.Current.Energy == Guest.Game.Current.Energy && Host.Match.Rival.Peak == Guest.Game.Peak);
            Check(Guest.Match.Rival.Current.Energy == Host.Game.Current.Energy && Guest.Match.Rival.Peak == Host.Game.Peak);
        }

        public void Dispose() { Host.Dispose(); Guest.Dispose(); }
    }
}
