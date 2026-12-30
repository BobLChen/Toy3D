using Avalonia.Media;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed class TextureGraphCanvas(TextureGraphWindow editor) : GraphCanvas
{
    private TextureGraph? _cached;
    private Tile[] _tiles = [];
    protected override Tile[] Nodes
    {
        get
        {
            var graph = editor.Graph;
            if (_cached != graph)
            {
                _cached = graph;
                _tiles = graph.Nodes.Select(n => new Tile(n.Id, n.X, n.Y, n.Operation.ToString(), AccentFor(n),
                    Enumerable.Range(0, n.Ports).Select(n.Input).ToArray(), n.Id == graph.Output ? "MAP OUTPUT" : null, "RGBA")).ToArray();
            }
            return _tiles;
        }
    }

    protected override int Selection => editor.Selected;
    protected override void SelectNode(int id) => editor.SelectNode(id);
    private MapNode Find(int id) => editor.Graph.Nodes.Single(n => n.Id == id);
    protected override void MoveNode(int id, float x, float y) => editor.Replace(Find(id) with { X = x, Y = y });
    protected override void Connect(int id, int port, int source) => editor.Replace(Find(id).Connect(port, source));

    private static IBrush AccentFor(MapNode n) => n.Operation switch
    {
        MapOperation.Color or MapOperation.Image => Cool,
        MapOperation.Add or MapOperation.Multiply or MapOperation.Invert or MapOperation.Blend => Highlight,
        _ => Amber,
    };

    protected override void DrawSource(DrawingContext c, int id)
    {
        var node = Find(id);
        if (node.Operation == MapOperation.Color)
        {
            Label(c, node.Color.ToUpperInvariant(), new(12, 38), Secondary, 11, true);
            c.DrawRectangle(Brush.Parse(node.Color), null, new(12, 61, Card - 24, 30), 4, 4);
        }
        else if (node.Operation == MapOperation.Image)
        {
            Label(c, "Bitmap", new(12, 38), Muted);
            string path = Path.GetFileName(node.Image);
            Label(c, path == "" ? "No source" : path.Length > 16 ? path[..14] + "…" : path, new(12, 69), Text);
        }
        else
        {
            Label(c, "Frequency", new(12, 39), Muted);
            Label(c, $"{node.Scale:0.##}×", new(12, 64), Text, 16, true);
            if (node.Operation == MapOperation.Noise) Label(c, "SEED " + node.Seed, new(83, 69), Muted, 9, true);
            else if (node.Operation != MapOperation.Rings) Label(c, $"{node.Angle:0.#}°", new(99, 68), Secondary, 11, true);
        }
    }
}
