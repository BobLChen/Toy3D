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
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (Path.GetFileNameWithoutExtension(exe) == "dotnet") start.ArgumentList.Add(typeof(RoomCases).Assembly.Location);
        start.ArgumentList.Add("--lan-peer");
        using var peer = Process.Start(start) ?? throw new IOException("Could not start guest.");
        try
        {
            peer.StandardInput.WriteLine(room.Code);
            peer.StandardInput.Close();
            Wait(host, () => room.Phase == Phase.Ready);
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

    internal static void Guest()
    {
        using var guest = new Session(new Game(78));
        guest.KeyDown(Key.L);
        guest.Activate(Button.Join);
        foreach (char c in "127.0.0.1") guest.Type(c);
        guest.KeyDown(Key.Tab);
        foreach (char c in Console.ReadLine() ?? "") guest.Type(c);
        guest.KeyDown(Key.Enter);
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
