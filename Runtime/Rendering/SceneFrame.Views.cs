using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using Toy3D.Shaders;

namespace Toy3D.Rendering;

public sealed partial class SceneFrame
{
    private readonly List<SceneFrame> _views = [];
    private readonly GameObject?[] _subjects = new GameObject?[InputActions.MaxPlayers];
    private AssetLease<ShaderVariant>? _compositor;
    private SplitLayout _layout;

    /// <summary>Null uses the main camera's SplitScreen component. Single forces one camera.</summary>
    public SplitLayout? SplitOverride { get; set; }
    public int ViewCount => Math.Max(1, _views.Count);
    public SceneFrame View(int index) => index == 0 && _views.Count == 0 ? this : _views[index];
    internal ShaderVariant Compositor => _compositor!.Value;

    /// <summary>Normalized left, top, width, height. Three players share a full and two half tiles.</summary>
    public Vector4 Viewport(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)ViewCount);
        if (ViewCount == 1) return new(0, 0, 1, 1);
        if (ViewCount == 4) return new((index & 1) * 0.5f, (index >> 1) * 0.5f, 0.5f, 0.5f);
        float width = ViewCount == 3 && index > 0 ? 0.5f : 1;
        float second = index > 0 ? 0.5f : 0;
        float third = index > 1 ? 0.5f : 0;
        return _layout == SplitLayout.Stacked ? new(third, second, width, 0.5f) : new(second, third, 0.5f, width);
    }

    private bool BuildSplit(SceneWorld world, float aspect, Camera main)
    {
        var rig = world.Settings.MainCamera?.Node.Get<SplitScreen>();
        if (rig is not { Enabled: true } || !rig.Node.ActiveInHierarchy) rig = null;
        _layout = SplitOverride ?? rig?.Layout ?? SplitLayout.Single;
        if (_layout == SplitLayout.Single || world.Network != null) return false;
        if (!Enum.IsDefined(_layout)) throw new ArgumentOutOfRangeException(nameof(SplitOverride));
        var subjects = _subjects;
        Array.Clear(subjects);
        bool follow = rig?.FollowPlayers != false;
        if (follow)
        {
            foreach (var motor in world.Components<CharacterMotor>())
                if (motor.Enabled && motor.PlayerInput) Follow(motor.InputPlayer, motor.Node);
            foreach (var vehicle in world.Components<Vehicle>())
                if (vehicle.Enabled && vehicle.PlayerInput &&
                    vehicle.Node.Get<CharacterMotor>() is not { Enabled: true, PlayerInput: true })
                    Follow(vehicle.InputPlayer, vehicle.Node);
        }
        else
        {
            subjects[0] = main.Node;
            Include(1, rig!.Camera2);
            Include(2, rig.Camera3);
            Include(3, rig.Camera4);
        }
        int count = 0;
        for (int i = 0; i < subjects.Length; ++i)
            if (subjects[i] != null) subjects[count++] = subjects[i];
        if (count < 2) { Array.Clear(subjects); return false; }
        float distance = rig?.Distance ?? SplitScreen.DefaultDistance;
        float height = rig?.TargetHeight ?? 0;
        if (follow && !(distance is >= 0.1f and <= 10000 && height is >= -100 and <= 100))
            throw new InvalidDataException("Invalid split camera distance or height.");

        if (_views.Count == 0) Release();
        TrimViews(count);
        while (_views.Count < count) _views.Add(new(Assets, _pipelineAsset));
        _compositor ??= Assets.BuiltInShader("blit");
        for (int i = 0; i < count; ++i)
        {
            var lens = follow ? main : subjects[i]!.Get<Camera>()!;
            var area = Viewport(i);
            float ratio = aspect * area.Z / area.W;
            var pose = lens.Node.World;
            if (follow)
            {
                var offset = Vector3.Normalize(new(pose.M31, pose.M32, pose.M33)) * distance;
                pose.Translation = subjects[i]!.World.Translation + Vector3.UnitY * height + offset;
            }
            var camera = new CameraView(pose, ratio, lens.Near, lens.Far,
                lens.Orthographic ? lens.Height : float.DegreesToRadians(lens.FieldOfViewDegrees), lens.Orthographic);
            var child = _views[i];
            child.GpuSkinning = GpuSkinning;
            child.PickIndexBudget = PickIndexBudget;
            child.TransparentBackground = TransparentBackground;
            child.BeginBuild();
            child.BuildCamera(world, ratio, camera, lens);
            Triangles += child.Triangles;
            Culled += child.Culled;
        }
        Array.Clear(subjects);
        Coast = null;
        Trace = null;
        Camera = _views[0].Camera;
        Scene = _views[0].Scene;
        ClearColor = _views[0].ClearColor;
        return true;

        void Follow(int slot, GameObject node)
        {
            if (slot is < 1 or > InputActions.MaxPlayers || !node.ActiveInHierarchy) return;
            ref var current = ref subjects[slot - 1];
            if (current == null || GameObject.SceneOrder.Compare(node, current) < 0) current = node;
        }

        void Include(int index, GameObject? node)
        {
            if (node is not { IsAlive: true, ActiveInHierarchy: true } || node.Scene != world ||
                node.Get<Camera>() is not { Enabled: true } || Array.IndexOf(subjects, node) >= 0) return;
            subjects[index] = node;
        }
    }

    private void TrimViews(int count)
    {
        Exception? failure = null;
        while (_views.Count > count)
        {
            var child = _views[^1];
            _views.RemoveAt(_views.Count - 1);
            try { child.Dispose(); }
            catch (Exception error) { failure = failure == null ? error : new AggregateException(failure, error); }
        }
        if (count == 0)
        {
            _compositor?.Dispose();
            _compositor = null;
        }
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }
}
