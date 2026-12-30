using System.Numerics;
using Silk.NET.Vulkan;
using Toy3D.Scenes;
using Toy3D.Shaders;
using Toy3D.Vulkan;
using Stage = Silk.NET.Vulkan.PipelineStageFlags2;
using State = Toy3D.Rendering.ResourceState;

namespace Toy3D.Rendering;

/// <summary>A single-writer camera color version. Handles cannot cross graph recordings.</summary>
public readonly struct GraphTexture
{
    internal readonly CameraGraph Owner;
    internal readonly string Name;
    internal GraphTexture(CameraGraph owner, string name) => (Owner, Name) = (owner, name);
}

public delegate void RasterPass<T>(in T data, RasterContext context);

/// <summary>One camera submission, from uploads to presentation. Commands are recorded once per layout.</summary>
public sealed partial class CameraGraph
{
    private readonly RenderGraph _graph = new();
    private readonly Dictionary<string, Operation> _commands = new(StringComparer.Ordinal);
    private readonly HashSet<string> _colors = [];
    private bool _drawn, _closed;
    private readonly CameraLayout _layout;
    internal readonly record struct Operation(Stage Stage, Action<SceneRenderer.Execution> Execute,
        string? Input = null, string? Target = null, bool UsesScene = false, bool Blit = false,
        RenderFeature[]? Techniques = null);

    public RenderPath Path => _layout.Path;
    public bool IsHistoryPresentation => _layout.History;
    public int Width => _layout.Width;
    public int Height => _layout.Height;
    public Format Format => _layout.Format;
    internal CameraGraph(CameraLayout layout) => _layout = layout;

    private GraphTexture NewColor()
    {
        if (_closed) throw new InvalidOperationException("The camera graph has already been compiled.");
        string name = $"camera color {_colors.Count}";
        _graph.Temporary(name, "camera color");
        _colors.Add(name);
        return new(this, name);
    }

    private void Require(GraphTexture texture)
    {
        if (texture.Owner != this) throw new ArgumentException("Expected a texture from this camera graph.", nameof(texture));
    }

    private void Add(string name, Operation command, params ResourceUse[] uses)
    {
        if (name == "Output" && !_closed) throw new ArgumentException("Output is reserved for presentation.", nameof(name));
        _graph.Add(name, uses);
        _commands.Add(name, command);
    }

    public GraphTexture DrawScene()
    {
        if (_drawn) throw new InvalidOperationException("Draw the camera once and reuse the returned color version.");
        var color = NewColor();
        _drawn = true;
        _graph.Import("geometry");
        _graph.Import("textures");
        bool skin = _layout.Skinning && !IsHistoryPresentation;
        bool particles = _layout.ParticleSimulation && !IsHistoryPresentation;
        string meshes = particles ? "mesh geometry" : "geometry";
        if (particles) _graph.Import(meshes);
        if (skin) _graph.Import("bind geometry");
        Add("Upload", new(Stage.AllTransferBit, static c => c.Upload(), UsesScene: true),
            new(skin ? "bind geometry" : meshes, State.TransferDestination), new("textures", State.TransferDestination));
        if (skin)
            Add("Skinning", new(Stage.ComputeShaderBit, static c => c.Skinning()),
                new("bind geometry", State.StorageRead), new(meshes, State.StorageWrite));
        if (particles)
            Add("Particle simulation", new(Stage.ComputeShaderBit, static c => c.ParticleSimulation()),
                new(meshes, State.StorageRead), new("geometry", State.StorageWrite));
        if (Path == RenderPath.Realtime && !IsHistoryPresentation)
        {
            RecordRealtime(_layout.Features, color.Name);
            return color;
        }
        ResourceUse geometry = new("geometry", State.VertexIndex), textures = new("textures", State.Sampled);
        ResourceUse target = new(color.Name, State.Color);
        if (IsHistoryPresentation)
        {
            _graph.Import("history", State.StorageRead);
            Add("Composite", new(Stage.AllGraphicsBit, static c => c.Coast.PresentHistory(c), Target: color.Name,
                UsesScene: true, Techniques: [RenderFeature.FrameGeneration]), new("history", State.StorageRead), target);
        }
        else if (Path == RenderPath.PathTracing)
            Add("PathTrace", new(Stage.AllCommandsBit, static c => c.Trace(), Target: color.Name), geometry, textures, target);
        else
        {
            _graph.Temporary("depth", "D32");
            Add("Forward", new(Stage.AllGraphicsBit, static c => c.Forward(), Target: color.Name),
                geometry, textures, new("depth", State.Depth), target);
        }
        return color;
    }

    internal GraphTexture Composite()
    {
        var output = NewColor();
        Add("Split screen", new(Stage.AllGraphicsBit, static c => c.Composite(), Target: output.Name),
            new ResourceUse(output.Name, State.Color));
        return output;
    }

    public GraphTexture Clear(string name, Vector4 color)
    {
        if (!float.IsFinite(color.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(color));
        var output = NewColor();
        Add(name, new(Stage.AllGraphicsBit, c => c.Clear(color), Target: output.Name), new ResourceUse(output.Name, State.Color));
        return output;
    }

    /// <summary>Fullscreen triangle. Fragment set 0 binding 0 samples the input, with a vec4 push constant.</summary>
    public GraphTexture Blit(string name, GraphTexture input, ShaderVariant shader, Vector4 parameters)
    {
        ArgumentNullException.ThrowIfNull(shader);
        if (!float.IsFinite(parameters.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(parameters));
        Require(input);
        var output = NewColor();
        Add(name, new(Stage.AllGraphicsBit, c => c.Blit(shader, parameters), input.Name, output.Name, Blit: true),
            new(input.Name, State.Sampled), new(output.Name, State.Color));
        return output;
    }

    /// <summary>Sample a camera color and write a fresh version. Unused branches are removed automatically.</summary>
    public GraphTexture AddRasterPass<T>(string name, GraphTexture input, T data, RasterPass<T> render)
    {
        ArgumentNullException.ThrowIfNull(render);
        Require(input);
        var output = NewColor();
        Add(name, new(Stage.AllGraphicsBit, c => c.Raster(in data, render), input.Name, output.Name),
            new(input.Name, State.Sampled), new(output.Name, State.Color));
        return output;
    }

    internal CompiledCameraGraph Compile(GraphTexture final)
    {
        Require(final);
        if (_closed) throw new InvalidOperationException("The camera graph has already been compiled.");
        _closed = true;
        _graph.Export(final.Name);
        _graph.Import("submission");
        if (_layout.Canvas)
        {
            // Blend into the exported attachment in place. The token orders presentation after the load/store.
            _graph.Import("canvas ready");
            Add("UI", new(Stage.AllGraphicsBit | Stage.AllTransferBit, static c => c.Canvas(), Target: final.Name),
                new(final.Name, State.ColorLoad), new("canvas ready", State.StorageWrite));
            Add("Output", new(0, static c => c.Output()), new("canvas ready", State.StorageRead),
                new(final.Name, _layout.Output), new("submission", State.StorageWrite));
        }
        else
            Add("Output", new(0, static c => c.Output()), new(final.Name, _layout.Output),
                new("submission", State.StorageWrite));
        var plan = _graph.CompileFor("submission");
        return new(_layout, plan, _commands, _colors, final.Name);
    }
}
