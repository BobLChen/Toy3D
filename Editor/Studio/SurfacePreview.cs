using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Shaders;
using Toy3D.Shaders.Compiler;

namespace Toy3D.Editor.Studio;

/// <summary>Serializes glslc and GPU work off the UI thread. Time scrubbing only redraws.</summary>
internal sealed class SurfacePreview(ProjectPaths project) : Image, IAsyncDisposable
{
    private const int Size = 224;
    private readonly SemaphoreSlim _worker = new(1, 1);
    private readonly string _folder = ProjectPaths.Resolve(project.Library, ".preview-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _rgba = new byte[Size * Size * 4];
    private MaterialPreview? _preview;
    private WriteableBitmap? _image;
    private ShaderVariant? _shader;
    private string? _compiled;
    private bool _closed;

    public async Task RenderAsync(ShaderGraph graph, float time, bool sphere, CancellationToken token)
    {
        await _worker.WaitAsync(token);
        try
        {
            if (_closed) return;
            await Task.Run(() =>
            {
                string text = graph.Source(forwardOnly: true);
                if (_compiled != text || _shader == null)
                {
                    _shader = null;
                    Directory.CreateDirectory(_folder);
                    string stem = Path.Combine(_folder, "Preview");
                    File.WriteAllText(stem + ".shader", text);
                    new ShaderCompiler().CompileVariants(stem + ".shader", _folder);
                    _shader = ShaderVariant.Load(stem);
                    _compiled = text;
                }
                token.ThrowIfCancellationRequested();
                _preview ??= new(Size);
                var pixels = _preview.Render(_shader, time, sphere);
                for (int i = 0; i < pixels.Length; i++)
                {
                    var p = Vector4.Clamp(pixels[i], Vector4.Zero, Vector4.One);
                    _rgba[4 * i] = Srgb(p.X);
                    _rgba[4 * i + 1] = Srgb(p.Y);
                    _rgba[4 * i + 2] = Srgb(p.Z);
                    _rgba[4 * i + 3] = 255;
                }
                static byte Srgb(float x) => (byte)MathF.Round(255 * (x < 0.0031308f ? x * 12.92f : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f));
            }, token);
            token.ThrowIfCancellationRequested();
            if (_closed) return;
            var next = new WriteableBitmap(new(Size, Size), new Avalonia.Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
            using (var bitmap = next.Lock())
                for (int y = 0; y < Size; ++y)
                    Marshal.Copy(_rgba, y * Size * 4, bitmap.Address + y * bitmap.RowBytes, Size * 4);
            Source = next;
            _image?.Dispose();
            _image = next;
        }
        finally { _worker.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        Source = null;
        _image?.Dispose();
        await _worker.WaitAsync();
        try
        {
            _preview?.Dispose();
            if (Directory.Exists(_folder))
            {
                foreach (string suffix in new[] { ".shader", ".variants", ".vert.spv", ".frag.spv" })
                    File.Delete(ProjectPaths.Resolve(_folder, "Preview" + suffix));
                Directory.Delete(_folder);
            }
        }
        finally { _worker.Release(); }
    }
}
