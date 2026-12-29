using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor.Viewport;

public sealed class VulkanViewport : Control
{
    private Session? _session;
    private bool _attached;

    public override void Render(DrawingContext context) =>
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Connect();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Connect();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Connect();
    }

    private void Connect()
    {
        if (_session != null)
        {
            _ = _session.DisposeAsync();
            _session = null;
        }
        if (_attached && DataContext is Workspace workspace)
            _session = new Session(this, workspace);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == IsVisibleProperty)
            _session?.RequestFrame();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (DataContext is not Workspace workspace) return;
        if (e.Delta.Y > 0) workspace.ZoomIn();
        if (e.Delta.Y < 0) workspace.ZoomOut();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (DataContext is Workspace workspace) workspace.SelectTriangle();
        base.OnPointerPressed(e);
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly VulkanViewport _control;
        private readonly Workspace _workspace;
        private readonly TopLevel _top;
        private readonly Compositor _compositor;
        private readonly CompositionDrawingSurface _surface;
        private readonly CompositionSurfaceVisual _visual;
        private ScenePresenter? _presenter;
        private Task _pending = Task.CompletedTask;
        private Task? _closing;
        private bool _closed;
        private bool _queued;
        private bool _dirty;

        public Session(VulkanViewport control, Workspace workspace)
        {
            _control = control;
            _workspace = workspace;
            _top = TopLevel.GetTopLevel(control)!;
            _compositor = ElementComposition.GetElementVisual(control)!.Compositor;
            _surface = _compositor.CreateDrawingSurface();
            _visual = _compositor.CreateSurfaceVisual();
            _visual.Surface = _surface;
            ElementComposition.SetElementChildVisual(control, _visual);
            workspace.Register(this);
            workspace.PropertyChanged += Changed;
            _top.ScalingChanged += ScalingChanged;
            RequestFrame();
        }

        private void Changed(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(Workspace.X) or nameof(Workspace.Y) or nameof(Workspace.Scale)
                or nameof(Workspace.Rotation) or nameof(Workspace.Zoom) or nameof(Workspace.Visible)
                or nameof(Workspace.Playing) or nameof(Workspace.AllocatorIndex))
                RequestFrame();
        }

        private void ScalingChanged(object? sender, EventArgs args) => RequestFrame();

        public void RequestFrame()
        {
            if (_closed) return;
            _dirty = true;
            if (_queued) return;
            _queued = true;
            _compositor.RequestCompositionUpdate(() =>
            {
                if (_closed) return;
                _dirty = false;
                _pending = UpdateAsync();
            });
        }

        private async Task UpdateAsync()
        {
            bool presented = false;
            try
            {
                var bounds = _control.Bounds.Size;
                if (bounds.Width <= 0 || bounds.Height <= 0 || !_control.IsEffectivelyVisible) return;
                _visual.Size = new(bounds.Width, bounds.Height);
                var size = PixelSize.FromSize(bounds, _top.RenderScaling);
                if (_presenter == null)
                {
                    var interop = await _compositor.TryGetCompositionGpuInterop();
                    if (_closed) return;
                    _presenter = new ScenePresenter(interop ?? throw new NotSupportedException(
                        "The compositor cannot import Vulkan images."), _surface, _workspace);
                }
                await _presenter.PresentAsync(size);
                _workspace.Frames++;
                presented = true;
            }
            catch (Exception ex)
            {
                _workspace.Error = ex.Message;
                _workspace.Log($"Scene unavailable: {ex.Message}");
                Console.Error.WriteLine(ex);
                if (_presenter != null)
                {
                    var failed = _presenter;
                    _presenter = null;
                    await failed.DisposeAsync();
                }
            }
            finally
            {
                _queued = false;
                if (_dirty || (presented && _workspace.Playing)) RequestFrame();
            }
        }

        public ValueTask DisposeAsync() => new(_closing ??= CloseAsync());

        private async Task CloseAsync()
        {
            _closed = true;
            _top.ScalingChanged -= ScalingChanged;
            _workspace.PropertyChanged -= Changed;
            ElementComposition.SetElementChildVisual(_control, null);
            try
            {
                await _pending;
                if (_presenter != null) await _presenter.DisposeAsync();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally
            {
                _surface.Dispose();
                _workspace.Unregister(this);
            }
        }
    }
}
