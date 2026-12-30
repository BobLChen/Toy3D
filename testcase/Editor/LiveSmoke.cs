using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Toy3D.Assets.Build;
using Toy3D.Editor.Studio;
using Toy3D.Scenes;

namespace Toy3D.Editor;

internal sealed partial class SceneSmokeTest
{
    private async Task VerifyLive(StudioSession studio, string file, bool create)
    {
        string path = studio.FileName!;
        var disk = File.ReadAllBytes(path);
        var seed = studio.World.Serialize();
        var cube = studio.World.Nodes.Single(n => n.Name == "Cube").Id;
        GameObject Target() => studio.World.Find<GameObject>(cube)!;
        var moved = new Vector3(3, 2, 1);
        var scale = new Vector3(1.75f);
        async Task Until(Func<bool> done, string step)
        {
            for (int i = 0; i < 750 && !done(); i++) await Task.Delay(40);
            Check(done(), $"Live {step} · {host.SceneName} · {Target().Name}");
            Console.WriteLine($"[Live] {step} · revision {studio.Revision}");
        }
        Check(window.GetVisualDescendants().OfType<MenuItem>().Any(m => m.Header as string == "_Live"), "Live menu");
        studio.Select(cube);
        await studio.ConnectAsync(file, create, window.CanReceiveLive);
        if (create)
        {
            studio.Edit(_ => Target().Name = "Stone arch");
            await Until(() => Target().Transform.Position == moved, "Received position");
            Check(studio.LastSharedSelection == cube && studio.Document.CanUndo, "Peer selection and local history");
            studio.Undo();
            Check(Target().Name == "Cube" && Target().Transform.Position == moved, "Selective undo");
            await Until(() => Target().Transform.Scale == scale, "Received scale");
            studio.Undo(true);
            Check(Target().Name == "Stone arch" && Target().Transform.Scale == scale, "Selective redo");
            await Until(() => Target().Transform.Position == new Vector3(4, 5, 6), "Received confirmation");
            var other = LiveScene.Join(file, seed);
            var common = other.Exchange(other.Initial, seed);
            using var remote = SceneWorld.Deserialize(common.Content);
            var node = remote.Find<GameObject>(cube)!;
            host.TogglePreview();
            long paused = studio.Revision;
            node.Name = "Updated during play";
            common = other.Exchange(common, remote.Serialize(), cube);
            await Task.Delay(925);
            Check(studio.Revision == paused && Target().Name == "Stone arch", "No scene replacement during play");
            host.TogglePreview();
            await Until(() => Target().Name == node.Name, "Catch up after play");

            studio.Document.BeginEdit();
            Target().Name = "Market hall";
            node.Name = "Arcade";
            common = other.Exchange(common, remote.Serialize(), cube);
            await Task.Delay(500);
            Check(studio.LiveConflict == null && Target().Name == "Market hall", "Drag is one transaction");
            studio.Document.EndEdit();
            studio.Refresh(true);
            await Until(() => studio.LiveConflict?.Conflicts.Count == 1, "Conflicting names");
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                throw new InvalidOperationException("Expected a desktop application.");
            async Task Review(bool cancel, bool incoming)
            {
                var pending = studio.ReviewLiveAsync(window);
                await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
                var dialog = desktop.Windows.OfType<MergeWindow>().Single();
                try
                {
                    void Click(string label) => dialog.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.Tag as string == label || b.Content as string == label)
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (cancel) Click("Cancel");
                    else
                    {
                        Click(incoming ? "Disk Name" : "Local Name");
                        if (!incoming)
                        {
                            node.Name = "Late change";
                            common = other.Exchange(common, remote.Serialize(), cube);
                            dialog.UpdateLayout();
                            var panel = (Control)dialog.Content!;
                            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(
                                new((int)panel.Bounds.Width, (int)panel.Bounds.Height));
                            bitmap.Render(panel);
                            using var output = new FileStream(file + ".png", FileMode.CreateNew, FileAccess.Write);
                            bitmap.Save(output, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        }
                        Click("Apply to session");
                    }
                    await pending;
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }
            await Review(true, false);
            Check(studio.LiveConflict != null && Target().Name == "Market hall", "Cancel keeps local changes");
            await Review(false, false);
            await Until(() => studio.LiveConflict?.Conflicts[0].Incoming.Contains("Late change") == true, "Recheck stale conflict");
            await Review(false, true);
            Check(studio.LiveConflict == null && Target().Name == node.Name && studio.Document.Selected.Single().Id == cube,
                "Accept peer without losing selection");
            studio.Undo();
            Check(Target().Name == "Late change" && studio.Document.CanUndo, "Undo cannot silently overwrite a peer");
            string offline = file + ".disconnected";
            File.Move(file, offline);
            try
            {
                await Until(() => studio.LiveLabel.Contains("Offline"), "Detect disconnect");
                studio.Edit(_ => Target().Transform.Scale = new Vector3(2.5f));
            }
            finally { File.Move(offline, file); }
            await Until(() => studio.Revision == common.Number + 1 && !studio.LiveLabel.Contains("Offline"), "Reconnect and publish");
            var restored = other.Exchange(common, common.Content);
            using var actual = SceneWorld.Deserialize(restored.Content);
            Check(actual.Find<GameObject>(cube)!.Transform.Scale == new Vector3(2.5f), "Publish queued change after reconnect");
        }
        else
        {
            await Until(() => Target().Name == "Stone arch", "Received name");
            studio.Edit(_ => Target().Transform.Position = moved);
            await Until(() => Target().Name == "Cube", "Received undo");
            Check(Target().Transform.Position == moved, "Local translation survived remote undo");
            studio.Edit(_ => Target().Transform.Scale = scale);
            await Until(() => Target().Name == "Stone arch", "Received redo");
            studio.Edit(_ => Target().Transform.Position = new(4, 5, 6));
            await Until(() => studio.Revision >= 7, "Sent confirmation");
        }
        await studio.LeaveAsync();
        Check(!studio.Sharing && studio.Dirty && File.ReadAllBytes(path).SequenceEqual(disk), "Source asset left intact");
        Console.WriteLine("[Live] Disconnected with unsaved changes");
    }
}
