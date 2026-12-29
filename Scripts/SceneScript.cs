#if DEBUG
using Toy3D.HotReload;

[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(Toy3D.Scripts.SceneScript))]
#endif

namespace Toy3D.Scripts;

internal sealed class SceneScript : IDisposable
{
    private delegate TriangleTransform EvaluateFrame(TriangleTransform input, double seconds, bool preview);
    private readonly Action<string, bool> _report;
#if DEBUG
    private readonly LiveModule<EvaluateFrame>? _module;
    private static event Action<Type[]?>? Updated;
    private Action<Type[]?>? _refresh;

    public static void UpdateApplication(Type[]? updatedTypes) => Updated?.Invoke(updatedTypes);
#endif
    private EvaluateFrame? _evaluate;

    public SceneScript(Action<Action> post, Action<Type[]?> invalidate, Action<string, bool> report)
    {
        _report = report;
#if DEBUG
        if (!ScriptSources.Native)
        {
            try
            {
                _module = new(Path.Combine(ScriptSources.Root, "Scene"), "Toy3D.Scripts.Motion", "Evaluate",
                    post, evaluate =>
                    {
                        _evaluate = evaluate;
                        invalidate(null);
                    }, report);
                return;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                report($"Using compiled Motion  ·  {ex.Message}", true);
            }
        }
        else
        {
            _refresh = types => post(() =>
            {
                if (_refresh == null) return;
                _evaluate = Compiled;
                invalidate(types);
            });
            Updated += _refresh;
        }
#endif
        _evaluate = Compiled;
    }

    private static TriangleTransform Compiled(TriangleTransform input, double seconds, bool preview) =>
        Motion.Evaluate(input, seconds, preview);

    public TriangleTransform Evaluate(TriangleTransform input, double seconds, bool preview)
    {
        if (_evaluate == null) return input;
        try
        {
            var result = _evaluate(input, seconds, preview);
            if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) ||
                !float.IsFinite(result.Scale) || !float.IsFinite(result.RotationDegrees))
                throw new InvalidOperationException("Motion returned a non-finite transform.");
            return result;
        }
        catch (Exception ex)
        {
            _evaluate = null;
            _report($"Motion disabled  ·  {ex.Message}", true);
            return input;
        }
    }

    public void Dispose()
    {
        _evaluate = null;
#if DEBUG
        Updated -= _refresh;
        _refresh = null;
        _module?.Dispose();
#endif
    }
}
