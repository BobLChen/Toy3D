using Toy3D.Editor;

[MenuItem("Scene/Transform Nudge")]
public sealed class TransformNudge : EditorWindow
{
    public override void CreateGUI()
    {
        Row(() =>
        {
            var step = NumberField("Move by", 0.1m, 0.01m, 2, 0.05m);
            Button("Left", () => Scene.Nudge(x: -step.Value.GetValueOrDefault()));
            Button("Right", () => Scene.Nudge(x: step.Value.GetValueOrDefault()));
            Button("Up", () => Scene.Nudge(y: step.Value.GetValueOrDefault()));
            Button("Down", () => Scene.Nudge(y: -step.Value.GetValueOrDefault()));
        });
        Row(() =>
        {
            var angle = NumberField("Turn by", 15, 1, 180, 5);
            Button("Rotate left", () => Scene.Nudge(degrees: -angle.Value.GetValueOrDefault()));
            Button("Rotate right", () => Scene.Nudge(degrees: angle.Value.GetValueOrDefault()));
            Button("Reset", Scene.ResetTransform, primary: true);
        });
    }
}
