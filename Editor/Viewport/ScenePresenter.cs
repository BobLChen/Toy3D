using Avalonia;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Microsoft.Win32.SafeHandles;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using Toy3D.Editor.ViewModels;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Vulkan;

namespace Toy3D.Editor.Viewport;

internal sealed class ScenePresenter : IAsyncDisposable
{
    private static readonly string ImageType = OperatingSystem.IsWindows()
        ? KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaqueNtHandle
        : KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaquePosixFileDescriptor;
    private static readonly string SemaphoreType = OperatingSystem.IsWindows()
        ? KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaqueNtHandle
        : KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaquePosixFileDescriptor;

    private readonly ICompositionGpuInterop _interop;
    private readonly CompositionDrawingSurface _surface;
    private readonly Workspace _workspace;
    private readonly TriangleRenderer? _renderer;
    private readonly SceneRenderer? _scene;
    private readonly Studio.StudioSession? _studio;
    private ICompositionImportedGpuImage? _image;
    private ICompositionImportedGpuSemaphore? _rendered;
    private ICompositionImportedGpuSemaphore? _released;
    private PixelSize _size;
    private CoastStatus? _previousStatus;
    private int _views;

    public ScenePresenter(ICompositionGpuInterop interop, CompositionDrawingSurface surface, Workspace workspace)
    {
        if (!interop.SupportedImageHandleTypes.Contains(ImageType) ||
            !interop.SupportedSemaphoreTypes.Contains(SemaphoreType))
            throw new NotSupportedException("This GPU backend does not support Vulkan image and semaphore sharing.");
        _interop = interop;
        _surface = surface;
        _workspace = workspace;
        _studio = workspace.Studio;
        if (_studio != null)
        {
            _scene = SceneRenderer.CreateOffscreen(interop.DeviceLuid, interop.DeviceUuid,
                new FrameProfiler(default), workspace.Allocator);
            workspace.Device = _scene.DeviceName;
        }
        else
        {
            _renderer = TriangleRenderer.CreateOffscreen(interop.DeviceLuid, interop.DeviceUuid,
                new FrameProfiler(default), workspace.Allocator, workspace.TriangleVariant);
            _renderer.Background = default;
            workspace.Device = _renderer.DeviceName;
        }
        workspace.Log($"Vulkan 1.4  ·  {workspace.Device}");
    }

    public bool Accumulating => _scene?.Accumulating == true;

    public async Task PresentAsync(PixelSize size)
    {
        if ((_scene?.Strategy ?? _renderer!.Strategy) != _workspace.Allocator)
        {
            _renderer?.SwitchStrategy(_workspace.Allocator);
            _scene?.SwitchStrategy(_workspace.Allocator);
            _workspace.Log($"Buffer allocator  ·  {_workspace.Allocator.Name}");
        }
        if (size != _size)
        {
            await ReleaseImportsAsync();
            var target = _scene?.ResizeOffscreen(size.Width, size.Height) ??
                _renderer!.ResizeOffscreen(size.Width, size.Height);
            await ImportAsync(target, size);
            _size = size;
            _workspace.Resolution = $"{size.Width} × {size.Height}";
        }

        if (_studio != null)
        {
            var profile = _studio.Profile;
            _scene!.ProfilePasses = profile.Recording;
            if (profile.Recording) profile.Begin();
            _studio.Build((float)size.Width / size.Height);
            if (profile.Recording) profile.AfterBuild();
            _scene.Render(_studio.Frame, size.Width, size.Height);
            if (profile.Recording) profile.End(_studio, _scene);
            if (_views != _studio.Frame.ViewCount || _previousStatus != _scene.ActiveCoast ||
                !_workspace.Animating && !_scene.Accumulating || _scene.FramesPresented % 15 == 1)
            {
                _views = _studio.Frame.ViewCount;
                _previousStatus = _scene.ActiveCoast;
                var stats = _scene.Statistics;
                var gpu = stats.GpuMilliseconds is { } ms ? $"{ms:F2} ms" : "—";
                var mode = _scene.TraceSamples > 0 ? $"RT · {_scene.TraceSamples} spp" :
                    _studio.World.Settings.PathTracing && !_scene.SupportsPathTracing ? "RT unavailable" : $"{stats.DrawCalls} draws";
                if (_previousStatus is { } status)
                {
                    var resolve = status.Requested == status.Active ? status.Active.ToString() : $"{status.Active} fallback";
                    string path = (status.Deferred ? "" : "Forward · ") + (status.GpuDriven ? "" : "CPU draws · ") +
                        (status.HardwareRays ? "RT · " : "");
                    string debug = status.Debug switch
                    {
                        RenderFeature.None => "",
                        RenderFeature.MeshShader when !status.MeshShader => "Vertex fallback · ",
                        RenderFeature.VRS when !status.VariableRate => "1×1 fallback · ",
                        RenderFeature.RayTracing or RenderFeature.GI when !status.HardwareRays => "RT inactive · ",
                        RenderFeature.RayTracedShadow when status.Shadows != ShadowFilter.RayTraced => $"{status.Shadows} fallback · ",
                        RenderFeature.RTAO when status.Occlusion != AmbientOcclusion.RayTraced => $"{status.Occlusion} fallback · ",
                        >= RenderFeature.PCF and <= RenderFeature.RayTracedShadow => $"{status.Shadows} · ",
                        >= RenderFeature.SSAO and <= RenderFeature.RTAO => $"{status.Occlusion} · ",
                        _ => $"{status.Debug} · ",
                    };
                    if (status.Debug is RenderFeature.WorldPartition or RenderFeature.WorldStreaming)
                    {
                        var stream = _studio.Frame.StreamStatus;
                        debug += $"{stream.Active} meshes · {stream.ResidentAssets} assets · {stream.Pending}{(stream.Queued ? "+" : "")} loading · {stream.Failed} failed · ";
                    }
                    mode = $"{debug}{path}{resolve}{(status.FrameGeneration ? " + FG" : "")} · {stats.Instances:N0} visible";
                }
                if (_views > 1) mode = $"{_views} views · {mode}";
                _workspace.Metrics = $"{mode}   ·   {stats.Triangles:N0} tris   ·   " +
                    $"{(stats.BufferCapacity + stats.ImageBytes) / 1048576.0:F1} MB   ·   GPU {gpu}";
            }
        }
        else
        {
            _renderer!.SelectVariant(_workspace.TriangleVariant);
            _renderer.Transform = _workspace.Transform;
            _renderer.Visible = _workspace.Visible;
            _renderer.RenderOffscreen();
        }
        await _surface.UpdateWithSemaphoresAsync(_image!, _rendered!, _released!);
        if ((_scene?.FramesPresented ?? _renderer!.FramesPresented) == 1) _workspace.Log("Scene ready  ·  shared Vulkan image", ViewModels.LogLevel.Ready);
        _workspace.Error = null;
    }

    private async Task ImportAsync(SharedVulkanImage target, PixelSize size)
    {
        using var memory = target.ExportMemory();
        _image = _interop.ImportImage(new PlatformHandle(memory.DangerousGetHandle(), ImageType),
            new PlatformGraphicsExternalImageProperties
            {
                Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
                TopLeftOrigin = true,
                Width = size.Width,
                Height = size.Height,
                MemorySize = target.MemorySize,
                VulkanProperties = new PlatformGraphicsExternalImageVulkanProperties
                {
                    Layout = (int)ImageLayout.TransferSrcOptimal,
                    IsDedicatedAllocation = true,
                },
            });
        await CompleteImport(_image, memory);
        using var rendered = target.ExportRendered();
        _rendered = _interop.ImportSemaphore(new PlatformHandle(rendered.DangerousGetHandle(), SemaphoreType));
        await CompleteImport(_rendered, rendered);
        using var released = target.ExportReleased();
        _released = _interop.ImportSemaphore(new PlatformHandle(released.DangerousGetHandle(), SemaphoreType));
        await CompleteImport(_released, released);
    }

    private static async Task CompleteImport(ICompositionGpuImportedObject resource, SafeFileHandle handle)
    {
        await resource.ImportCompleted;
        // Vulkan consumes imported POSIX descriptors. NT handles remain owned by the exporter.
        if (!OperatingSystem.IsWindows()) handle.SetHandleAsInvalid();
    }

    private async Task ReleaseImportsAsync()
    {
        _size = default;
        if (_image != null) await _image.DisposeAsync();
        if (_rendered != null) await _rendered.DisposeAsync();
        if (_released != null) await _released.DisposeAsync();
        _image = null;
        _rendered = _released = null;
    }

    public async ValueTask DisposeAsync()
    {
        try { await ReleaseImportsAsync(); }
        finally { _renderer?.Dispose(); _scene?.Dispose(); }
    }
}
