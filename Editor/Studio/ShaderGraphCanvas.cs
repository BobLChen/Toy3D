using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed class ShaderGraphCanvas(ShaderGraphWindow editor) : GraphCanvas
{
    private Tile[] _tiles = [];
    private SurfaceNode[]? _cached;

    protected override Tile[] Nodes
    {
        get
        {
            if (_cached == editor.Nodes) return _tiles;
            _cached = editor.Nodes;
            _tiles = _cached.Select(n => new Tile(n.Id, n.X, n.Y, n.Operation.ToString(),
                n.Output ? Green : n.Ports > 0 ? Highlight : n.Operation == SurfaceOp.Constant ? Amber : Cool,
                Enumerable.Range(0, n.Ports).Select(n.Input).ToArray(), n.Output ? "OUT" : null, n.Output ? null : "VEC4")).ToArray();
            return _tiles;
        }
    }

    protected override int Selection => editor.Selected;
    protected override void SelectNode(int id) => editor.SelectNode(id);
    private SurfaceNode Find(int id) => editor.Nodes.Single(n => n.Id == id);
    protected override void MoveNode(int id, float x, float y) => editor.Replace(Find(id) with { X = x, Y = y });
    protected override void Connect(int id, int port, int source) => editor.Replace(Find(id).Connect(port, source));

    internal static string PortName(SurfaceNode node, int index) => node.Operation switch
    {
        SurfaceOp.SmoothStep => new[] { "Low", "High", "Value" }[index],
        SurfaceOp.Mix when index == 2 => "Weight",
        SurfaceOp.SampleTexture => "UV",
        SurfaceOp.Alpha or SurfaceOp.Roughness or SurfaceOp.Metallic => "X",
        SurfaceOp.BaseColor or SurfaceOp.Emission => "RGB",
        _ => node.Ports == 1 ? "Input" : index == 0 ? "A" : "B",
    };
    protected override string PortLabel(Tile tile, int index) => PortName(Find(tile.Id), index);

    protected override void DrawSource(DrawingContext c, int id)
    {
        var node = Find(id);
        if (node.Operation == SurfaceOp.Constant)
        {
            var v = node.Value;
            static byte ToByte(float v) => (byte)MathF.Round(MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f) * 255);
            var swatch = Color.FromRgb(ToByte(v.X), ToByte(v.Y), ToByte(v.Z));
            c.FillRectangle(new SolidColorBrush(swatch), new Rect(12, 35, 32, 18), 3);
            Label(c, $"#{swatch.R:X2}{swatch.G:X2}{swatch.B:X2}", new(52, 36), Text, 11, true);
            string F(float x) => x.ToString("G3", CultureInfo.InvariantCulture);
            Label(c, $"{F(v.X)}  {F(v.Y)}  {F(v.Z)}  {F(v.W)}", new(12, 68), Muted, 10, true);
            return;
        }
        Label(c, node.Operation == SurfaceOp.Time ? "Simulation" : "Per fragment", new(12, 39), Muted, 11);
        Label(c, node.Operation switch
        {
            SurfaceOp.Time => "Seconds",
            SurfaceOp.UV => "Tiled UV",
            SurfaceOp.Tint => "Material RGBA",
            SurfaceOp.Fresnel => "Grazing angle",
            _ => "World space",
        }, new(12, 67), Cool, 12);
    }
}
