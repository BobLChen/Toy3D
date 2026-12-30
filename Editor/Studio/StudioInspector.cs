using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using Toy3D.Shaders;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;
using Transform = Toy3D.Scenes.Transform;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector : StudioPanel
{
    private Avalonia.Vector _offset;
    private Guid? _previous;

    protected override Control CreateGUI()
    {
        var body = new StackPanel();
        var key = Studio.Inspected?.Id ?? Studio.Document.Selection.FirstOrDefault();
        if (_previous != key) _offset = default;
        _previous = key;
        try
        {
            if (Studio.Inspected is { } asset) Asset(body, asset);
            else if (Studio.Document.Selected.ToArray() is { Length: > 0 } nodes) Objects(body, nodes);
            else Settings(body);
        }
        catch (Exception e) { body.Children.Add(Note(e.GetBaseException().Message)); }
        body.IsEnabled = !Studio.Document.Playing;
        Control content = Studio.Document.Playing ? new StackPanel { Children = { Preview(), body } } : body;
        var scroll = new ScrollViewer { Content = content };
        scroll.ScrollChanged += (_, _) => _offset = scroll.Offset;
        scroll.Loaded += (_, _) => scroll.Offset = _offset;
        return scroll;
    }

    private static StackPanel Group(StackPanel body, string title, string icon, Control? action = null)
    {
        body.Children.Add(SectionBar(title, icon, action));
        var rows = new StackPanel { Margin = new Thickness(12, 9, 12, 12), Spacing = 6 };
        body.Children.Add(rows);
        return rows;
    }

    private void Objects(StackPanel body, GameObject[] nodes)
    {
        var root = nodes[0];
        var name = nodes.Length == 1
            ? (Control)Input(root.Name, value => Studio.Edit(_ =>
            {
                if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Enter an object name.");
                root.Name = value;
            }))
            : Label($"{nodes.Length} objects selected", "section");
        var header = new Grid
        {
            ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(11, 12),
            Children = { SmallIcon("Scene", Highlight) },
        };
        Grid.SetColumn(name, 1);
        name.Margin = new Thickness(8, 0);
        header.Children.Add(name);
        var enabled = Flag("Active", root.Active, on => Studio.Edit(_ =>
        {
            foreach (var node in nodes) node.Active = on;
        }));
        Grid.SetColumn(enabled, 2);
        header.Children.Add(enabled);
        body.Children.Add(header);

        foreach (var part in root.Components)
        {
            var parts = nodes.Select(n => n.Components.FirstOrDefault(c => c.GetType() == part.GetType()))
                .OfType<Component>().ToArray();
            if (parts.Length != nodes.Length) continue;
            var info = Studio.World.Schema.Types.Get(part.GetType());
            var actions = part is Transform
                ? IconButton("Reset", "Reset transform", () => Studio.Edit(_ =>
                {
                    foreach (var p in parts) ((Transform)p).Local = Core.Geometry.Transform3.Identity;
                }))
                : IconButton("Minus", "Remove component", () => Studio.Edit(world =>
                {
                    foreach (var p in parts) world.Remove(p);
                }));
            var group = Group(body, Words(info.Name), part switch
            {
                Camera => "Camera", Transform => "Move", MeshRenderer => "Renderer", MeshFilter => "Scene", _ => "Bolt",
            }, actions);
            Describe(group, parts);
            if (part is ParticleEmitter emitter && parts.Length == 1)
            {
                var graph = ActionButton("Particle graph", () => Studio.Guard(() =>
                    _ = new ParticleGraphWindow(Studio, emitter).ShowDialog(Window(this))), "Bolt");
                graph.Tag = "Particle graph";
                group.Children.Add(graph);
                if (emitter.NodeCount > 0) group.Children.Add(Note($"{emitter.NodeCount} nodes    ·    Saved with this emitter"));
            }
            if (part is FullBodyIK)
                group.Children.Add(Note("Add IK Goal to hands, feet or the head. Keep targets outside this hierarchy. IK Joint can limit rotation or set an initial bend."));
            if (part is IKGoal effector && parts.Length == 1 && effector.Target == null)
                group.Children.Add(ActionButton("Create IK target", () => Studio.Edit(world =>
                {
                    var target = world.Create(effector.Node.Name + " · Goal");
                    target.Transform.Local = effector.MarkerPose();
                    effector.Target = target;
                }), "Plus"));
            if (part is NavigationLink link && parts.Length == 1)
            {
                group.Children.Add(Note("Place both markers on the floor. Leave the surfaces empty to detect them automatically."));
                if (link.Landing == null)
                    group.Children.Add(ActionButton("Create landing", () => Studio.Edit(world =>
                    {
                        var marker = world.Create(link.Node.Name + " · Landing");
                        marker.Transform.Position = link.Node.World.Translation + System.Numerics.Vector3.UnitX * 2;
                        link.Landing = marker;
                    }), "Plus"));
                else
                {
                    group.Children.Add(ActionButton("Select landing", () => Studio.Select(link.Landing.Id)));
                    group.Children.Add(Note($"{System.Numerics.Vector3.Distance(link.Node.World.Translation, link.Landing.World.Translation):F2} m    ·    " +
                        (link.Bidirectional ? "Both directions" : "One way")));
                }
            }
            if (part is NavigationAgent agent && parts.Length == 1 && !Studio.Document.Playing) BehaviorTree(body, agent);
            if (part is AnimationPlayer player && parts.Length == 1) BlendTree(group, player);
            if (part is TimelineTrack { ClipCount: > 0 } track && parts.Length == 1) ClipFields(group, track);
            if (part is TimelineTrack { Times.Length: > 1 } timed && parts.Length == 1) EasingEditor(body, timed);
            if (part is Coast coast && parts.Length == 1) Rendering(body, coast);
            if (part is Camera camera && nodes.Length == 1)
                group.Children.Add(ActionButton(Studio.World.Settings.MainCamera == camera ? "Main camera" : "Set as main camera",
                    () => Studio.Edit(world => world.Settings.MainCamera = camera), "Camera"));
        }

        var add = ActionButton("Add component", () => { }, "Plus");
        var items = new List<MenuItem>();
        var offered = new HashSet<Type> { typeof(Coast) };
        Offer<MeshFilter>();
        Offer<MeshRenderer>();
        Offer<Camera>();
        if (nodes.All(n => n == Studio.World.Settings.MainCamera?.Node)) Offer<SplitScreen>();
        else offered.Add(typeof(SplitScreen));
        Offer<DirectionalLight>();
        Offer<LocalLight>();
        offered.Add(typeof(ParticleEmitter));
        offered.Add(typeof(EntityRenderer));
        offered.Add(typeof(Toy3D.Gameplay.WaveField));
        if (nodes.All(n => n.Get<EntityRenderer>() == null && n.Get<Toy3D.Gameplay.WaveField>() == null)) Offer<ParticleEmitter>();
        if (nodes.All(n => n.Get<ParticleEmitter>() == null))
        {
            Offer<EntityRenderer>();
            Offer<Toy3D.Gameplay.WaveField>();
        }
        Offer<Spin>();
        Offer<Collider>();
        Offer<RigidBody>();
        Offer<Joint>();
        offered.Add(typeof(Cloth));
        offered.Add(typeof(Breakable));
        if (nodes.All(n => n.Get<Breakable>() == null && n.Get<MeshFilter>()?.Shape is null or Primitive.Quad or Primitive.Imported))
            Offer<Cloth>();
        if (nodes.All(n => n.Get<Cloth>() == null && (n.Get<MeshFilter>() switch
        {
            { Shape: Primitive.Imported, Submesh: -1 } => n.Get<Collider>() is null or
                { Shape: ColliderShape.ConvexHull or ColliderShape.TriangleMesh, IsTrigger: false, Enabled: true },
            null or { Shape: Primitive.Cube } => n.Get<Collider>() is null or
                { Shape: ColliderShape.Box, IsTrigger: false, Enabled: true },
            _ => false,
        }))) Offer<Breakable>();
        Offer<CharacterMotor>();
        Offer<Vehicle>();
        Offer<VehicleWheel>();
        Offer<StreamingCell>();
        Offer<NavigationGrid>();
        Offer<NavigationLink>();
        Offer<Blackboard>();
        Offer<NavigationAgent>();
        Offer<AnimationPlayer>();
        Offer<Timeline>();
        Offer<TimelineTrack>();
        Offer<TwoBoneIK>();
        Offer<FullBodyIK>();
        Offer<IKGoal>();
        Offer<IKJoint>();
        Offer<AudioSource>();
        Offer<AudioListener>();
        Offer<NetworkTransform>();
        Offer<SaveTransfer>();
        Offer<Collectible>();
        if (nodes.Length == 1)
        {
            Offer<Coast>();
            Offer<CoastLighting>();
            Offer<CoastFilm>();
            Offer<CoastEffects>();
            Offer<Ocean>();
            Offer<SunAndSky>();
        }
        foreach (var script in Studio.World.Schema.Scripts)
        {
            if (offered.Contains(script.Type) || nodes.All(script.AttachedTo)) continue;
            items.Add(Item(Words(script.Type.Name), () => Studio.Edit(_ =>
            {
                foreach (var node in nodes) if (!script.AttachedTo(node)) script.Attach(node);
            })));
        }
        Menu(add, items);
        add.IsEnabled = items.Count != 0;
        add.Margin = new Thickness(12, 0, 12, 12);
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        body.Children.Add(add);

        var renderers = nodes.Select(n => n.Get<MeshRenderer>()).OfType<MeshRenderer>().ToArray();
        if (renderers.Length == nodes.Length)
        {
            var materials = renderers.Select(r => r.Material).OfType<Material>().Distinct().ToArray();
            var create = IconButton("Plus", "Create and assign a shared material", () => Studio.Edit(world =>
            {
                var mat = world.CreateMaterial("Material " + (world.Materials.Count() + 1));
                foreach (var renderer in renderers) renderer.Material = mat;
            }));
            var section = Group(body, materials.Length > 1 ? $"{materials.Length} materials" : "Material", "Renderer", create);
            if (materials.Length > 0)
            {
                if (materials.Length == 1)
                    section.Children.Add(Field("Name", Input(materials[0].Name, value =>
                        Studio.Edit(_ => materials[0].Name = value))));
                Describe(section, materials);
                if (materials.All(m => m.Shader == materials[0].Shader)) Keywords(section, materials);
            }
        }

        void Offer<T>() where T : Component, new()
        {
            offered.Add(typeof(T));
            if (nodes.All(n => n.Get<T>() != null)) return;
            items.Add(Item(Words(typeof(T).Name), () => Studio.Edit(world =>
            {
                foreach (var node in nodes)
                {
                    if (node.Get<T>() != null) continue;
                    if ((typeof(T) == typeof(Collider) || typeof(T) == typeof(RigidBody)) && node.Get<Collider>() == null)
                    {
                        var collider = world.Add<Collider>(node);
                        if (node.Get<MeshFilter>()?.Shape == Primitive.Sphere) collider.Shape = ColliderShape.Sphere;
                        if (node.Get<MeshFilter>()?.Shape == Primitive.Quad) collider.Size = new(1, 1, 0.04f);
                        if (node.Get<MeshFilter>()?.Shape == Primitive.Plane)
                        {
                            collider.Size = new(1, 0.1f, 1);
                            collider.Center = new(0, -0.05f, 0);
                        }
                    }
                    if (typeof(T) == typeof(Cloth) || typeof(T) == typeof(Breakable))
                    {
                        bool cloth = typeof(T) == typeof(Cloth);
                        if (node.Get<MeshFilter>() == null) world.Add<MeshFilter>(node).Shape = cloth ? Primitive.Quad : Primitive.Cube;
                        if (node.Get<MeshRenderer>() == null) world.Add<MeshRenderer>(node).Material = world.CreateMaterial(cloth ? "Cloth" : "Debris");
                        if (!cloth && node.Get<Collider>() == null)
                            world.Add<Collider>(node).Shape = node.Get<MeshFilter>()!.Shape == Primitive.Imported
                                ? ColliderShape.ConvexHull : ColliderShape.Box;
                    }
                    if (typeof(T) == typeof(ParticleEmitter) || typeof(T) == typeof(EntityRenderer) || typeof(T) == typeof(Toy3D.Gameplay.WaveField))
                    {
                        if (node.Get<MeshFilter>() == null) world.Add<MeshFilter>(node);
                        if (node.Get<MeshRenderer>() == null)
                            world.Add<MeshRenderer>(node).Material = world.CreateMaterial(typeof(T) == typeof(ParticleEmitter) ? "Particles" : "Instances");
                        if (typeof(T) == typeof(Toy3D.Gameplay.WaveField) && node.Get<EntityRenderer>() == null)
                            world.Add<EntityRenderer>(node);
                    }
                    if (typeof(T) == typeof(Vehicle))
                    {
                        if (node.Get<RigidBody>() == null) world.Add<RigidBody>(node).Mass = 1200;
                        if (node.Get<Collider>() == null) world.Add<Collider>(node).Size = new(1.8f, 0.55f, 3.6f);
                    }
                    if (typeof(T) == typeof(Collectible))
                        (node.Get<Collider>() ?? world.Add<Collider>(node)).IsTrigger = true;
                    if (typeof(T) != typeof(Collider)) world.Add<T>(node);
                }
            })));
        }
    }

    private void Describe(StackPanel rows, EngineObject[] targets)
    {
        var instance = targets[0];
        foreach (var property in Studio.World.Schema.Types.Get(instance.GetType()).InspectorProperties)
        {
            if (instance is AnimationPlayer player && (property.Name switch
            {
                "ParameterY" or "DriverY" => !player.TwoDimensional,
                "Parameter" or "Driver" or "MotionMatching" => player.BlendClips.Length == 0,
                "MotionRoot" or "PoseWeight" => !player.MotionMatching,
                "Clip" or "MovingClip" => player.BlendClips.Length != 0,
                _ => false,
            })) continue;
            if (instance is Cloth fabric && (fabric.Node.Get<MeshFilter>()?.Shape == Primitive.Imported
                ? property.Name is "Columns" or "Rows" : property.Name is "PinBand" or "WeldSeams")) continue;
            if (instance is Breakable solid && (solid.Imported
                ? property.Name is "Columns" or "Rows" or "Layers"
                : property.Name is "MeshPieces" or "FractureSeed" or "InteriorTint" or "Precompute")) continue;
            if (instance is Breakable { FractureLevels: 1 } && property.Name == "ChildThresholdScale") continue;
            if (instance is SplitScreen split && targets.Length == 1 && (property.Name switch
            {
                "Camera2" or "Camera3" or "Camera4" => split.FollowPlayers,
                "Distance" or "TargetHeight" => !split.FollowPlayers,
                _ => false,
            })) continue;
            if (instance is TwoBoneIK ik && targets.Length == 1 && (property.Name switch
            {
                "Target" => ik.GroundFoot,
                "GroundLayers" or "SlopeLimit" or "SoleHeight" or "SoleUp" or "StepUp" or "PlantHeight" or
                    "ReleaseMargin" or "LockRadius" => !ik.GroundFoot,
                _ => false,
            })) continue;
            if (instance is Transform && property.Name == "Enabled" || property.Name == "Keywords") continue;
            if (instance is Coast && targets.Length == 1 && property.Name is "MeshShading" or "VariableRate" or "OcclusionCulling" or "Foliage" or "Grass" or "UsePvs") continue;
            if (instance is MeshFilter { Shape: not Primitive.Imported } && property.Name is "Mesh" or "Submesh") continue;
            if (instance is LocalLight { Shadows: LocalShadow.Off } && property.Name is "ShadowStrength" or "ShadowBias") continue;
            if (instance is LocalLight { Shadows: not LocalShadow.RayTraced } && property.Name == "ShadowRadius") continue;
            if (instance is LocalLight { Type: LocalLightType.Point } && property.Name is "InnerDegrees" or "OuterDegrees") continue;
            if (instance is Collider c && targets.Length == 1 && property.Name switch
            {
                nameof(Collider.Size) => c.Shape != ColliderShape.Box,
                nameof(Collider.Radius) => c.Shape is not (ColliderShape.Sphere or ColliderShape.Capsule),
                nameof(Collider.Mesh) => c.Shape is not (ColliderShape.TriangleMesh or ColliderShape.ConvexHull),
                nameof(Collider.Height) => c.Shape != ColliderShape.Capsule,
                _ => false,
            }) continue;
            var value = property.GetValue(instance);
            var title = property.Name switch
            {
                "DegreesPerSecond" => "Speed (°/s)",
                "TextureOverride" => "Map override",
                "UseModelMaterials" => "Model colors",
                "FieldOfViewDegrees" => "FOV (°)",
                "Orthographic" => "Ortho",
                _ => Words(property.Label),
            };
            if (targets.Skip(1).Any(t => !Equals(property.GetValue(t), value))) title += " *";
            var control = Editor(property, value, targets);
            if (instance is AnimationPlayer && property.Name == nameof(AnimationPlayer.MotionMatching))
                control.Tag = "Motion matching";
            control.IsEnabled = !property.ReadOnly;
            rows.Children.Add(Field(title, control, title.Length > 10 ? 106 : 83));
        }
    }

    private Control Editor(EnginePropertyInfo field, object? value, EngineObject[] targets)
    {
        void Set(object? next) => Studio.Edit(_ =>
        {
            foreach (var t in targets)
            {
                field.SetValue(t, next);
                if (field.Name == "Shader" && t is Material material)
                {
                    material.Keywords = [];
                    Studio.ValidateShader(material);
                }
                if (t is MeshFilter { Shape: Primitive.Imported } filter)
                {
                    if (field.Name == "Mesh") filter.Submesh = -1;
                    using var model = Studio.Assets.AcquireMesh(filter.Mesh);
                    if (filter.Submesh >= model.Value.Parts.Length) throw new InvalidDataException("Invalid submesh.");
                }
            }
        });

        var type = Nullable.GetUnderlyingType(field.ValueType) ?? field.ValueType;
        if (type == typeof(bool)) return Flag("", value is true, b => Set(b));
        if (type.IsEnum)
        {
            var values = Enum.GetValues(type).Cast<object>().Where(v => v is not Primitive.Imported ||
                Studio.Assets.Catalog.Entries.Any(a => a.Kind == AssetKind.Model)).ToArray();
            return Choice(values.Select(v => v.ToString()!).ToArray(), Array.IndexOf(values, value), i => Studio.Edit(_ =>
            {
                foreach (var t in targets)
                {
                    field.SetValue(t, values[i]);
                    if (t is MeshFilter filter && field.Name == "Shape")
                    {
                        filter.Mesh = filter.Shape == Primitive.Imported
                            ? Studio.Assets.Catalog.Entries.First(a => a.Kind == AssetKind.Model).Id : Guid.Empty;
                        filter.Submesh = -1;
                    }
                }
            }));
        }
        if (type == typeof(Material) || type == typeof(Camera) || type == typeof(GameObject))
        {
            EngineObject[] options = type == typeof(Material) ? Studio.World.Materials.ToArray() :
                type == typeof(GameObject) && targets[0] is SplitScreen rig
                    ? Studio.World.Nodes.Where(n => n != rig.Node && n.Get<Camera>() != null).ToArray() :
                type == typeof(GameObject) && targets[0] is TimelineTrack
                    ? Studio.World.Nodes.Where(n => n.Get<Timeline>() != null).ToArray() :
                type == typeof(GameObject) && targets[0] is NavigationLink
                    ? Studio.World.Nodes.Where(n => field.Name == nameof(NavigationLink.Landing)
                        ? targets.All(t => ((NavigationLink)t).Node != n) : n.Get<NavigationGrid>() != null).ToArray() :
                type == typeof(GameObject) && targets[0] is NavigationAgent && field.Name == nameof(NavigationAgent.BlackboardNode)
                    ? Studio.World.Nodes.Where(n => n.Get<Blackboard>() != null).ToArray() :
                type == typeof(GameObject) ? Studio.World.Nodes.ToArray() :
                Studio.World.Nodes.Select(n => n.Get<Camera>()).OfType<Camera>().ToArray();
            return Choice(["None", .. options.Select(o => o is Camera c ? c.Node.Name : o.Name)],
                Array.IndexOf(options, value) + 1, i => Set(i == 0 ? null : options[i - 1]));
        }
        if (type == typeof(Guid))
        {
            var kind = field.Name switch
            {
                "Prefab" => AssetKind.Prefab,
                "Sound" => AssetKind.Audio,
                "Shader" => AssetKind.Shader, "Mesh" => AssetKind.Model, "Clip" or "MovingClip" => AssetKind.Animation,
                _ => AssetKind.Texture,
            };
            var assets = Studio.Assets.Catalog.Entries.Where(a => a.Kind == kind).ToArray();
            var ids = new List<Guid?>();
            var titles = new List<string>();
            if (field.AllowsNull) { ids.Add(null); titles.Add("Inherit"); }
            if (targets[0] is Collider) { ids.Add(Guid.Empty); titles.Add("From Mesh Filter"); }
            else if (kind != AssetKind.Model) { ids.Add(Guid.Empty); titles.Add(kind == AssetKind.Shader ? "Toy3D / Mesh" : "None"); }
            foreach (var a in assets) { ids.Add(a.Id); titles.Add(a.Path); }
            return Choice([.. titles], ids.IndexOf((Guid?)value), i => Set(ids[i]));
        }
        if (type == typeof(Vector4) && field.AllowsNull)
        {
            if (value == null) return ActionButton("Override tint", () => Set(Vector4.One), "Plus");
            var panel = new DockPanel();
            var reset = IconButton("Reset", "Inherit tint", () => Set(null));
            DockPanel.SetDock(reset, Avalonia.Controls.Dock.Right);
            panel.Children.Add(reset);
            panel.Children.Add(Components((Vector4)value, field, targets));
            return panel;
        }
        if (value is Vector2 or Vector3 or Vector4 or Quaternion) return Components(value, field, targets);
        return Input(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "", text =>
            Studio.Guard(() => Set(Convert.ChangeType(text, type, CultureInfo.InvariantCulture))));
    }

    private Control Components(object value, EnginePropertyInfo property, EngineObject[] targets)
    {
        var data = Values(value);
        var panel = new Grid { ColumnDefinitions = new(string.Join(',', Enumerable.Repeat("*", data.Length))), ColumnSpacing = 3 };
        IBrush[] accents = [Red, Green, Highlight, Secondary];
        for (int i = 0; i < data.Length; i++)
        {
            int axis = i;
            var input = Input(data[i].ToString("0.###", CultureInfo.InvariantCulture), text => Studio.Edit(_ =>
            {
                float next = float.Parse(text, CultureInfo.InvariantCulture);
                foreach (var target in targets)
                {
                    var values = Values(property.GetValue(target) ?? value);
                    values[axis] = next;
                    object updated = value switch
                    {
                        Quaternion => Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(values[1]),
                            float.DegreesToRadians(values[0]), float.DegreesToRadians(values[2])),
                        Vector4 => new Vector4(values),
                        Vector3 => new Vector3(values),
                        _ => new Vector2(values),
                    };
                    property.SetValue(target, updated);
                }
            }));
            input.Padding = new Thickness(4, 0, 2, 0);
            input.BorderBrush = accents[i];
            input.BorderThickness = new Thickness(2, 0, 0, 0);
            ToolTip.SetTip(input, value is Quaternion ? $"{"XYZ"[axis]} rotation in degrees" :
                (value is Vector4 ? "RGBA" : "XYZ")[axis].ToString());
            Grid.SetColumn(input, i);
            panel.Children.Add(input);
        }
        return panel;

        static float[] Values(object input) => input switch
        {
            Vector2 v => [v.X, v.Y],
            Vector3 v => [v.X, v.Y, v.Z],
            Vector4 v => [v.X, v.Y, v.Z, v.W],
            Quaternion q => [
                float.RadiansToDegrees(MathF.Asin(Math.Clamp(2 * (q.W * q.X - q.Y * q.Z), -1, 1))),
                float.RadiansToDegrees(MathF.Atan2(2 * (q.W * q.Y + q.Z * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y))),
                float.RadiansToDegrees(MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z)))],
            _ => throw new ArgumentException("Expected a numeric vector."),
        };
    }

    private void Keywords(StackPanel section, Material[] materials)
    {
        var first = materials[0];
        if (first.Shader != Guid.Empty && ShaderGraph.IsSource(Studio.Assets.Catalog[first.Shader].Path))
        {
            section.Children.Add(ActionButton("Edit shader graph",
                () => ShaderGraphWindow.Open(this, Studio, Studio.Assets.Catalog[first.Shader].Path), "Code"));
            return;
        }
        using var lease = first.Shader == Guid.Empty ? Studio.Assets.BuiltInShader("mesh", first.Keywords) :
            Studio.Assets.Shader(first.Shader, first.Keywords);
        foreach (var set in lease.Value.Interface.Definition.KeywordSets)
        {
            int current = Array.FindIndex(set.Keywords, k => first.Keywords.Contains(k));
            if (current < 0) current = Array.IndexOf(set.Keywords, ShaderKeywordSet.Off);
            string title = set.Kind == ShaderKeywordKind.MultiCompile ? "Variant" : "Feature";
            section.Children.Add(Field(title, Choice(set.Keywords.Select(k => k == "_" ? "Off" : k).ToArray(), current,
                i => Studio.Edit(_ =>
                {
                    foreach (var mat in materials)
                    {
                        var retained = mat.Keywords.Except(set.Keywords);
                        mat.Keywords = set.Keywords[i] == "_" ? [.. retained] : [.. retained, set.Keywords[i]];
                        Studio.ValidateShader(mat);
                    }
                }))));
        }
    }

    private static CheckBox Flag(string text, bool value, Action<bool> apply)
    {
        var check = new CheckBox
        {
            Content = text, IsChecked = value, Height = 26, MinHeight = 0, Padding = new Thickness(2, 0),
        };
        check.IsCheckedChanged += (_, _) => apply(check.IsChecked == true);
        return check;
    }

    private static string Words(string name) => name is "IKGoal" or "IKJoint" ? "IK " + name[2..] : string.Concat(name.Select((c, i) =>
        i > 0 && char.IsUpper(c) && char.IsLower(name[i - 1]) ? " " + c : c.ToString()));
}
