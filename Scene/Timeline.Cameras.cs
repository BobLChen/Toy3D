using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Hard cuts are a separate lane. Never overwrite the authored scene camera during playback.</summary>
public sealed partial class Timeline
{
    public const int MaxCuts = 1024;
    [EngineProperty(Hidden = true)] private double[] CutTimes { get; set; } = [];
    [EngineProperty(Hidden = true)] private Camera[] CutCameras { get; set; } = [];
    public int CutCount => CutTimes.Length;
    public (double Start, Camera Camera) CutAt(int index) => (CutTimes[index], CutCameras[index]);

    public Camera? CurrentCamera
    {
        get
        {
            if (!IsAlive || !Enabled || !Node.ActiveInHierarchy || Time >= Duration) return null;
            int index = Array.BinarySearch(CutTimes, Time);
            if (index < 0) index = ~index - 1;
            if (index < 0) return null;
            var camera = CutCameras[index];
            return camera is { IsAlive: true, Enabled: true } && camera.Node.ActiveInHierarchy ? camera : null;
        }
    }

    public void SetCut(double time, Camera camera)
    {
        int index = Array.BinarySearch(CutTimes, time);
        ReplaceCut(index, (time, camera));
    }

    public void MoveCut(int index, double time)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)CutCount);
        if (CutTimes[index] == time) return;
        if (Array.BinarySearch(CutTimes, time) >= 0) throw new InvalidOperationException("A cut already exists at this time.");
        ReplaceCut(index, (time, CutCameras[index]));
    }

    public void RemoveCut(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)CutCount);
        ReplaceCut(index, null);
    }

    internal void RemoveCameras(HashSet<Camera> cameras)
    {
        int keep = 0;
        for (int i = 0; i < CutCount; ++i)
        {
            if (cameras.Contains(CutCameras[i])) continue;
            CutTimes[keep] = CutTimes[i];
            CutCameras[keep++] = CutCameras[i];
        }
        if (keep == CutCount) return;
        CutTimes = CutTimes[..keep];
        CutCameras = CutCameras[..keep];
        UpdateCamera();
    }

    private void ReplaceCut(int index, (double Start, Camera Camera)? replacement)
    {
        var next = new List<(double Start, Camera Camera)>(CutCount + 1);
        for (int i = 0; i < CutCount; ++i) if (index != i) next.Add(CutAt(i));
        if (replacement.HasValue) next.Add(replacement.Value);
        next.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var times = next.Select(c => c.Start).ToArray();
        var cameras = next.Select(c => c.Camera).ToArray();
        ValidateCuts(times, cameras);
        CutTimes = times;
        CutCameras = cameras;
        UpdateCamera();
    }

    private void ValidateCuts(double[] times, Camera[] cameras)
    {
        if (times.Length > MaxCuts || times.Length != cameras.Length)
            throw new InvalidDataException("Invalid number of camera cuts.");
        for (int i = 0; i < times.Length; i++)
            if (!(times[i] >= 0 && times[i] < Duration && (i == 0 || times[i] > times[i - 1])) ||
                cameras[i] is not { IsAlive: true } camera || camera.Node.Scene != Node.Scene)
                throw new InvalidDataException("Expected ordered camera cuts inside the timeline and cameras from this scene.");
    }

    private void UpdateCamera()
    {
        if (_ready && CutCount > 0 && Time >= CutTimes[0] && Time < Duration) Node.Scene.CameraDirector = this;
        else if (Node.Scene.CameraDirector == this) Node.Scene.CameraDirector = null;
    }
}
