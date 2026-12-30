using Avalonia.Media;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed class ParticleGraphCanvas(ParticleGraphWindow editor) : GraphCanvas
{
    private Tile[] _tiles = [];
    private ParticleNode[]? _cached;
    protected override Tile[] Nodes
    {
        get
        {
            if (_cached != editor.Nodes)
            {
                _cached = editor.Nodes;
                _tiles = _cached.Select(n => new Tile(n.Id, n.X, n.Y, n.Operation.ToString(),
                    n.Output ? Green : n.Ports > 0 ? Highlight : n.Operation == ParticleOp.Constant ? Amber : Cool,
                    Enumerable.Range(0, n.Ports).Select(n.Input).ToArray(),
                    !n.Output ? null : n.Spawn ? "SPAWN" : n.Operation is ParticleOp.Tint or ParticleOp.Size ? "DISPLAY" : "UPDATE",
                    n.Output ? null : "VEC4")).ToArray();
            }
            return _tiles;
        }
    }

    protected override int Selection => editor.Selected;
    protected override void SelectNode(int id) => editor.SelectNode(id);
    private ParticleNode Find(int id) => editor.Nodes.Single(n => n.Id == id);
    protected override void MoveNode(int id, float x, float y) => editor.Replace(Find(id) with { X = x, Y = y });
    protected override void Connect(int id, int port, int source) => editor.Replace(Find(id).Connect(port, source));
    protected override string PortLabel(Tile tile, int index) =>
        tile.Ports == 1 ? "Input" : index == 2 ? "Weight" : base.PortLabel(tile, index);

    protected override void DrawSource(DrawingContext c, int id)
    {
        var node = Find(id);
        if (node.Operation == ParticleOp.Constant)
        {
            var v = node.Value;
            Label(c, "Components", new(12, 38), Muted, 10, true);
            string Format(float f) => f.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
            Label(c, $"X {Format(v.X),-6} Y {Format(v.Y)}", new(12, 57), Text, 11, true);
            Label(c, $"Z {Format(v.Z),-6} W {Format(v.W)}", new(12, 76), Text, 11, true);
            return;
        }
        Label(c, node.Operation is ParticleOp.Ring or ParticleOp.Direction or ParticleOp.Random ? "At birth" : "Per particle",
            new(12, 38), Muted, 11);
        string note = node.Operation switch
        {
            ParticleOp.Ring => "XZ unit circle",
            ParticleOp.Direction => "Unit sphere",
            ParticleOp.Random => "Stable 0 – 1",
            ParticleOp.Phase => "Age / lifetime",
            ParticleOp.Age => "Seconds",
            ParticleOp.Speed => "Meters / second",
            ParticleOp.Position => "From origin",
            _ => "World vector",
        };
        Label(c, note, new(12, 67), Cool, 12);
    }
}
