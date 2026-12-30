using System.Numerics;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.UI;

internal sealed class ObjectiveHud(SceneWorld world, Multiplayer? session, GameSession? game = null) : IDisposable
{
    private SceneWorld? _scene;
    private GameObject[] _goals = world.Nodes.Where(n => n.Get<Collectible>() != null).ToArray();
    private bool _chinese;
    private SplitLayout _split;
    private readonly UiCanvas _canvas = new();
    private int _remaining = -1, _slot = -1, _inputRevision = -1;

    public void AddTo(SceneFrame frame, int width, int height)
    {
        if (game != null && (game.World != _scene || _chinese != (game.Settings.Language == "zh")))
        {
            _scene = game.World;
            _chinese = game.Settings.Language == "zh";
            _goals = _scene.Nodes.Where(n => n.Get<Collectible>() != null).ToArray();
            _canvas.Invalidate();
        }
        if (_goals.Length == 0) return;
        int remaining = _goals.Count(n => n.IsAlive && n.ActiveInHierarchy);
        var split = frame.ViewCount != 2 ? SplitLayout.Single :
            frame.Viewport(1).X > 0 ? SplitLayout.SideBySide : SplitLayout.Stacked;
        int revision = (_scene ?? world).Input.Revision;
        if (_inputRevision != revision || _split != split || remaining != _remaining || _slot != (session?.LocalSlot ?? 0))
        {
            _inputRevision = revision;
            _split = split;
            _remaining = remaining;
            _slot = session?.LocalSlot ?? 0;
            _canvas.Invalidate();
        }
        float scale = Math.Clamp(Math.Min(width / 1100f, height / 620f), 0.3f, 1.5f);
        var size = new Vector2(width / scale, height / scale);
        var placement = CanvasPlacement.Screen(new(width, height), size, Vector2.Zero, scale);
        frame.Overlays.Add(placement.Layer(_canvas.Render(size, scale, Draw)));
    }

    private void Draw(UiCanvas c)
    {
        var t = c.Theme;
        int count = _goals.Length - _remaining;
        var x = c.Bounds.Width;
        var y = c.Bounds.Height;
        if (_split != SplitLayout.Single)
        {
            bool across = _split == SplitLayout.SideBySide;
            if (across) c.Panel(new(x / 2 - 1, 0, 2, y), t.Panel);
            else c.Panel(new(0, y / 2 - 1, x, 2), t.Panel);
            for (int i = 0; i < 2; ++i)
            {
                float tx = across ? x * (0.32f + i * 0.36f) - 35 : x / 2 - 35;
                float ty = 22 + (across ? 0 : y / 2 * i);
                c.Panel(new(tx, ty, 70, 34), t.Panel, 10);
                c.Circle(tx + 18, ty + 17, 5, i == 0 ? new(255, 185, 48) : new(60, 239, 224));
                c.Label(new(tx + 32, ty + 5, 32, 24), i == 0 ? "P1" : "P2", 14, t.Text, Face.Mono);
            }
        }
        c.Panel(new(24, 22, 244, 72), t.Panel, 12);
        c.Circle(44, 44, 5, new(255, 195, 62));
        c.Label(new(59, 31, 142, 26), _remaining == 0 ? (_chinese ? "已完成" : "Complete") : (_scene ?? world).Settings.Name, 17, t.Text, Face.Strong);
        c.Label(new(196, 32, 54, 24), $"{count} / {_goals.Length}", 14, t.Accent, Face.Mono, TextAlign.Right);
        int bars = Math.Min(_goals.Length, 24);
        for (int i = 0; i < bars; i++)
            c.Panel(new(40 + 216f * i / bars, 68, 216f / bars - 4, 6),
                (i + 1) * _goals.Length <= count * bars ? t.Accent : t.Edge, 3);
        var current = _scene ?? world;
        bool coop = session == null && current.Nodes.Any(n => n.Get<CharacterMotor>() is { PlayerInput: true, InputPlayer: 2 });
        if (session?.PartnerName is { } partner)
        {
            string yellow = session.Server ? session.AccountName! : partner;
            string blue = session.Server ? partner : session.AccountName!;
            c.Panel(new(x - 310, 22, 286, 72), t.Panel, 12);
            for (int i = 0; i < 2; ++i)
            {
                bool me = session.Server == (i == 0);
                c.Circle(x - 290, 44 + 28 * i, 5, i == 0 ? new(255, 185, 48) : new(60, 239, 224));
                c.Label(new(x - 276, 32 + 28 * i, 206, 24), i == 0 ? yellow : blue, 13, t.Text, Face.Mono);
                if (me) c.Label(new(x - 70, 32 + 28 * i, 30, 24), "YOU", 12, t.Accent, Face.Mono, TextAlign.Right);
            }
        }
        else
        {
            c.Panel(new(x - 177, 22, 153, 38), t.Panel, 10);
            c.Circle(x - 158, 41, 5, _slot == 0 ? new(255, 175, 44) : new(60, 239, 224));
            c.Label(new(x - 142, 29, 111, 24), coop ? (_chinese ? "分屏  F8" : "SPLIT  F8") :
                session == null ? (_chinese ? "本地" : "LOCAL") : session.Server ? "HOST" : $"PLAYER {_slot}",
                13, t.Text, Face.Mono);
        }
        var map = current.Input;
        string Hint(int player)
        {
            string keys = map.KeyName("Vertical", 1, player) + map.KeyName("Horizontal", -1, player) +
                map.KeyName("Vertical", -1, player) + map.KeyName("Horizontal", 1, player);
            if (keys == "↑←↓→") keys = _chinese ? "方向键" : "Arrows";
            var jump = map.KeyName("Jump", player: player);
            var sprint = map.KeyName("Sprint", player: player);
            return _chinese ? $"{keys}  移动    {sprint}  加速    {jump}  跳跃" :
                $"{keys}  Move    {sprint}  Run    {jump}  Jump";
        }
        string first = Hint(1), second = coop ? Hint(2) : "";
        float size = coop ? 12 : 13;
        float a = Math.Max(coop ? 332 : 366, c.Measure(first, size, Face.Mono) + 48);
        float b = coop ? Math.Max(332, c.Measure(second, size, Face.Mono) + 48) : 0;
        float left = (x - a - b) / 2;
        c.Panel(new(left, y - 62, a + b, 38), t.Panel, 10);
        if (coop)
        {
            c.Circle(left + 20, y - 43, 5, new(255, 185, 48));
            c.Label(new(left + 34, y - 56, a - 38, 26), first, size, t.Text, Face.Mono);
            c.Line(left + a, y - 53, left + a, y - 33, t.Edge);
            c.Circle(left + a + 18, y - 43, 5, new(60, 239, 224));
            c.Label(new(left + a + 32, y - 56, b - 36, 26), second, size, t.Text, Face.Mono);
        }
        else c.Label(new(left + 8, y - 56, a - 16, 26), first, size, t.Text, Face.Mono, TextAlign.Center);
    }

    public void Dispose() => _canvas.Dispose();
}
