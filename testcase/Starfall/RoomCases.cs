using System.Diagnostics;
using System.Net;
using Silk.NET.Input;
using Starfall;
using static Tests;
using Button = Starfall.Button;

// Exercise the same controls and default port used by players in two independent processes.
internal static class RoomCases
{
    internal static void Host()
    {
        // The LAN shortcut must work even when the saved solo board has ended.
        using var host = new Session(new Game(new Turn(
            [2,4,2,4, 4,2,4,2, 2,4,2,4, 4,2,4,2], 2, 0, 0, 0, 77, false)));
        Check(host.Modal == Popup.Loss);
        host.KeyDown(Key.L);
        while (!IPAddress.IsLoopback(host.LocalAddress)) host.Activate(Button.Cycle);
        host.Activate(Button.Host);
        var room = host.Match ?? throw new IOException("Cannot open the local Starfall room on TCP 47836.");
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test executable.");
        var start = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true, UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (Path.GetFileNameWithoutExtension(exe) == "dotnet") start.ArgumentList.Add(typeof(RoomCases).Assembly.Location);
        start.ArgumentList.Add("--lan-peer");
        start.ArgumentList.Add(room.RoomNumber.ToString());
        using var peer = Process.Start(start) ?? throw new IOException("Could not start guest.");
        try
        {
            Wait(host, () => room.Phase == Phase.Pending);
            host.KeyDown(Key.Enter);
            Check(room.Phase == Phase.Ready && room.Local == null);
            host.KeyDown(Key.Enter);
            Wait(host, () => room.Phase == Phase.Running);
            PlayOne(host);
            Wait(host, () => room.Phase == Phase.Result);
            Check(room.Rival!.Current.Moves == 1 && room.Message.Contains("你赢了"));
            host.KeyDown(Key.Enter);
            Check(host.Match == null && host.Game.Current.Moves == 0 && host.Modal == Popup.Loss);
            Check(peer.WaitForExit(3000) && peer.ExitCode == 0);
        }
        finally
        {
            if (!peer.HasExited) { peer.Kill(); peer.WaitForExit(); }
        }
    }

    private static Button FindRoom(Session guest, uint number)
    {
        while (guest.Page > 0) guest.Activate(Button.Previous);
        for (int i = 0; i < guest.PageCount; ++i)
        {
            for (var action = Button.Room1; action <= Button.Room3; action++)
                if (guest.RoomAt(action) is { } room && room.Address.Equals(IPAddress.Loopback) && room.Number == number)
                    return action;
            if (guest.Page + 1 < guest.PageCount) guest.Activate(Button.Next);
        }
        return Button.None;
    }

    internal static void Guest(uint number)
    {
        using var guest = new Session(new Game(78));
        guest.KeyDown(Key.L);
        Wait(guest, () => FindRoom(guest, number) != Button.None);
        guest.Activate(FindRoom(guest, number));
        var room = guest.Match ?? throw new IOException("Could not enter the local room.");
        Wait(guest, () => room.Phase == Phase.Running);
        PlayOne(guest);
        Wait(guest, () => room.Rival!.Current.Moves == 1);
        guest.KeyDown(Key.Escape);
        Check(guest.Modal == Popup.Leave);
        guest.KeyDown(Key.Enter);
        Check(room.Phase == Phase.Result && room.Message == "已认输");
        guest.KeyDown(Key.Enter);
        Check(guest.Match == null && guest.Game.Current.Moves == 0);
    }

    internal static void Workflow(Action<string, Session>? capture = null)
    {
        using var host = new Session(new Game(321));
        using var guest = new Session(new Game(456));
        foreach (var session in new[] { host, guest })
        {
            session.KeyDown(Key.L);
            while (!IPAddress.IsLoopback(session.LocalAddress)) session.Activate(Button.Cycle);
        }
        host.Activate(Button.Host);
        var room = host.Match ?? throw new IOException("Local test room unavailable.");
        uint number = room.RoomNumber, code = room.Code;
        Check(room.Phase == Phase.Waiting);
        capture?.Invoke("waiting", host);
        Apply();
        capture?.Invoke("request", host);
        host.Activate(Button.Decline);
        Until(() => guest.Match?.Phase == Phase.Error && room.Phase == Phase.Waiting);
        Check(guest.Match!.Message.Contains("未获同意"));
        guest.KeyDown(Key.Escape);
        Apply();
        host.Activate(Button.Approve);
        Until(() => guest.Match?.Phase == Phase.Ready && room.Phase == Phase.Ready);
        capture?.Invoke("ready", host);
        using (var extra = Duel.Request(new Listing(IPAddress.Loopback, number)))
        {
            Until(() => { extra.Pump(); return extra.Phase == Phase.Error; });
            Check(room.Phase == Phase.Ready && guest.Match?.Phase == Phase.Ready);
        }
        guest.KeyDown(Key.Escape);
        Until(() => room.Phase == Phase.Waiting && FindRoom(guest, number) != Button.None);
        Check(room.RoomNumber == number && room.Code == code && guest.Modal == Popup.Lan);
        guest.Activate(Button.Join);
        foreach (char c in "127.0.0.1") guest.Type(c);
        guest.KeyDown(Key.Tab);
        foreach (char c in code.ToString()) guest.Type(c);
        guest.KeyDown(Key.Enter);
        Until(() => guest.Match?.Phase == Phase.Ready && room.Phase == Phase.Ready);
        Check(guest.Match!.RoomNumber == number && room.Local == null && guest.Game == guest.Solo);

        void Until(Func<bool> ready)
        {
            Check(SpinWait.SpinUntil(() =>
            {
                host.PumpDuel();
                guest.PumpDuel();
                return ready();
            }, 5000), $"LAN workflow stalled: {host.Match?.Phase} / {guest.Match?.Phase}");
        }

        void Apply()
        {
            Until(() => FindRoom(guest, number) != Button.None);
            var button = FindRoom(guest, number);
            if (capture == null) guest.Activate(button);
            else
            {
                capture("lobby", guest);
                var center = guest.Buttons.Single(b => b.Action == button).Area.Center;
                guest.Down(center);
                guest.Release(center);
            }
            Until(() => guest.Match?.Phase == Phase.Pending && room.Phase == Phase.Pending);
            Check(room.Local == null && guest.Match!.Local == null);
            guest.KeyDown(Key.Enter);
            Check(guest.Match!.Phase == Phase.Pending);
        }
    }

    private static void Wait(Session session, Func<bool> ready)
    {
        Check(SpinWait.SpinUntil(() =>
        {
            session.PumpDuel();
            if (session.Match?.Phase == Phase.Error) throw new IOException(session.Match.Message);
            return ready();
        }, 8000), "LAN state did not advance");
    }

    private static void PlayOne(Session player)
    {
        foreach (var key in new[] { Key.Left, Key.Right, Key.Down, Key.Up })
        {
            player.KeyDown(key);
            if (player.Game.Current.Moves == 1) return;
        }
        throw new InvalidOperationException("Opening should allow a move.");
    }
}
