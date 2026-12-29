using System;
using Toy3D.Editor;

[MenuItem("Scene/Transform Nudge")]
public sealed class TransformNudge : EditorWindow
{
    public override void CreateGUI()
    {
        Row(() =>
        {
            var step = NumberField("Move by", 0.1m, 0.01m, 2, 0.05m);
            Button("Left", () => Scene.X = Math.Max(-2, Scene.X - step.Value.GetValueOrDefault()));
            Button("Right", () => Scene.X = Math.Min(2, Scene.X + step.Value.GetValueOrDefault()));
            Button("Up", () => Scene.Y = Math.Min(2, Scene.Y + step.Value.GetValueOrDefault()));
            Button("Down", () => Scene.Y = Math.Max(-2, Scene.Y - step.Value.GetValueOrDefault()));
        });
        Row(() =>
        {
            var angle = NumberField("Turn by", 15, 1, 180, 5);
            Button("Rotate left", () => Scene.Rotation = (Scene.Rotation - angle.Value.GetValueOrDefault()) % 360);
            Button("Rotate right", () => Scene.Rotation = (Scene.Rotation + angle.Value.GetValueOrDefault()) % 360);
            Button("Reset", Scene.ResetTransform, primary: true);
        });
    }
}
