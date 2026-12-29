using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Toy3D.Scripts;
#if DEBUG
using Toy3D.HotReload;
#endif

namespace Toy3D.Editor.ViewModels;

public sealed partial class Workspace
{
    private delegate Control BuildInspector(Action<decimal> rotate, Action reset);
    private SceneScript _scene = null!;
#if DEBUG
    private LiveModule<BuildInspector>? _inspector;
#endif
    [ObservableProperty] public partial IDataTemplate? QuickActions { get; private set; }

    private void StartScripts()
    {
        static void Post(Action action) => Dispatcher.UIThread.Post(action);
        void Report(string message, bool error) => Log(message, error ? LogLevel.Error : LogLevel.Ready);
        _scene = new SceneScript(Post, InvalidateScripts, Report);
#if DEBUG
        if (!ScriptSources.Native)
        {
            try
            {
                _inspector = new(Path.Combine(ScriptSources.Root, "Inspector"), "Toy3D.Scripts.QuickActions",
                    "Build", Post, InstallInspector, Report);
                return;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Report($"Using compiled QuickActions  ·  {ex.Message}", true);
            }
        }
#endif
        BuildCompiledInspector();
    }

    private void InvalidateScripts(Type[]? types)
    {
        OnPropertyChanged(nameof(Transform));
#if DEBUG
        if (!ScriptSources.Native) return;
        // A change in any project can affect computed properties or the UI builder.
        OnPropertyChanged(string.Empty);
        BuildCompiledInspector();
        try { Development.ViewRefresh.Invalidate(types); }
        catch (Exception ex) { Log($"Failed to refresh editor UI  ·  {ex.Message}", LogLevel.Error); }
        var assembly = types?.FirstOrDefault()?.Assembly.GetName().Name;
        Log($"Hot Reload  ·  {assembly ?? "changes applied"}", LogLevel.Ready);
#endif
    }

    private void BuildCompiledInspector()
    {
        try { InstallInspector(Scripts.QuickActions.Build); }
        catch (Exception ex) { Log(ex.Message, LogLevel.Error); }
    }

    private void InstallInspector(BuildInspector build)
    {
        Control Create() => build(angle => Rotation = (Rotation + angle) % 360, ResetTransform)
            ?? throw new InvalidOperationException("QuickActions.Build must return a control.");

        // Build before publishing so a bad edit leaves the previous inspector intact.
        // Docking can create another view before the previous one has detached.
        Control? first = Create();
        QuickActions = new FuncDataTemplate<Workspace>((_, _) => Interlocked.Exchange(ref first, null) ?? Create());
    }

    private void StopScripts()
    {
#if DEBUG
        _inspector?.Dispose();
#endif
        QuickActions = null;
        _scene.Dispose();
    }
}
