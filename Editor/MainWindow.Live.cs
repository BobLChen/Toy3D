using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Toy3D.Editor.Studio;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor;

public sealed partial class MainWindow
{
    private MenuItem LiveMenu(StudioSession studio)
    {
        var start = Item("Start shared session…", () => RunStudio(() => Connect(true)));
        var join = Item("Join shared session…", () => RunStudio(() => Connect(false)));
        var review = Item("Review conflicts…", () => RunStudio(() => studio.ReviewLiveAsync(this)));
        var focus = Item("Frame last shared selection", () =>
        {
            studio.Select(studio.LastSharedSelection);
            studio.Focus();
        });
        var leave = Item("Leave session", () => RunStudio(studio.LeaveAsync));
        var menu = new MenuItem
        {
            Header = "_Live",
            Items = { start, join, new Separator(), review, focus, new Separator(), leave },
        };
        menu.SubmenuOpened += (_, _) =>
        {
            bool editable = !studio.Document.Playing && !studio.Document.Editing;
            start.IsEnabled = join.IsEnabled = !studio.Sharing && editable && studio.FileName != null;
            review.IsEnabled = editable && studio.LiveConflict != null;
            focus.IsEnabled = editable && studio.World.Find<Scenes.GameObject>(studio.LastSharedSelection) != null;
            leave.IsEnabled = studio.Sharing;
        };
        return menu;

        async Task Connect(bool create)
        {
            var type = new FilePickerFileType("Toy3D live session") { Patterns = ["*.toylive"] };
            using var file = create
                ? await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Start a new session in a trusted shared folder", DefaultExtension = "toylive",
                    SuggestedFileName = $"{studio.Name}-{DateTime.Now:yyyyMMdd-HHmmss}.toylive",
                    FileTypeChoices = [type],
                })
                : (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Join a trusted shared session", AllowMultiple = false, FileTypeFilter = [type],
                })).FirstOrDefault();
            if (file?.TryGetLocalPath() is not { } path || _shuttingDown || studio != _workspace.Studio) return;
            await studio.ConnectAsync(path, create, CanReceiveLive);
        }
    }

    internal bool CanReceiveLive() => !_changing && !_shuttingDown && IsEnabled && !OwnedWindows.Any(w => w.IsVisible) &&
        (FocusManager?.GetFocusedElement() as Avalonia.Visual)?.GetSelfAndVisualAncestors()
            .Any(c => c is TextBox or Slider or ComboBox) != true;
}
