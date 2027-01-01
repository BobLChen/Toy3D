using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Toy3D.Assets;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private int _bindingIndex;

    private void Bindings(StackPanel body, ProjectPaths project)
    {
        var input = new InputActions();
        input.Load(project);
        var all = input.Bindings;
        var rows = Group(body, "Input actions", "Bolt");
        _bindingIndex = Math.Clamp(_bindingIndex, 0, all.Length - 1);
        var current = all[_bindingIndex];
        int player = current.Player;
        var action = Input(current.Action, _ => { });
        var control = Input(current.Control, _ => { });
        var scale = Input(current.Scale.ToString("G", CultureInfo.InvariantCulture), _ => { });
        var dead = Input(current.DeadZone.ToString("G", CultureInfo.InvariantCulture), _ => { });
        rows.Children.Add(Field("Binding", Choice(all.Select(b => $"P{b.Player}  ·  {b.Action}  ·  {b.Control}").ToArray(), _bindingIndex,
            i => { _bindingIndex = i; Studio.Refresh(); })));
        rows.Children.Add(Field("Local player", Choice(Enumerable.Range(1, InputActions.MaxPlayers)
            .Select(i => $"Player {i}").ToArray(), player - 1, i => player = i + 1)));
        rows.Children.Add(Field("Action", action));
        rows.Children.Add(Field("Control", control));
        rows.Children.Add(Field("Scale", scale));
        rows.Children.Add(Field("Dead zone", dead));
        rows.Children.Add(Note("Use Key.W, Mouse.Left, Pad.A or Pad2.A through Pad4.A. Changes apply on the next Play."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        buttons.Children.Add(ActionButton("Apply", () => Save(0), primary: true));
        buttons.Children.Add(ActionButton("Add", () => Save(1)));
        buttons.Children.Add(ActionButton("Remove", () => Save(-1)));
        rows.Children.Add(buttons);

        void Save(int mode) => Studio.Guard(() =>
        {
            var items = all.ToList();
            if (mode == -1)
            {
                items.RemoveAt(_bindingIndex);
                input.Configure(items.ToArray());
            }
            else
            {
                var value = new InputBinding(action.Text!.Trim(), control.Text!.Trim(),
                    float.Parse(scale.Text!, CultureInfo.InvariantCulture), float.Parse(dead.Text!, CultureInfo.InvariantCulture), player);
                if (mode == 0) items[_bindingIndex] = value;
                else items.Add(value);
                input.Configure(items.ToArray());
                _bindingIndex = Array.IndexOf(input.Bindings, value);
            }
            input.Save(project);
            Studio.Refresh();
        });
    }

    private StackPanel Preview()
    {
        var session = Studio;
        var scene = session.World;
        var node = session.Document.Selected.FirstOrDefault();
        var body = new StackPanel();
        var rows = Group(body, "Live simulation", "Bolt");
        var info = Note("");
        rows.Children.Add(info);
        Slider? seek = null;
        Action? updateBlend = null;
        Action? updateTree = node?.Get<NavigationAgent>() is { StepCount: > 0 } behavior ? ObserveTree(body, behavior) : null;
        Action? updateBoard = null;
        if (node?.Get<Blackboard>() is { } || node?.Get<NavigationAgent>()?.BlackboardNode != null)
        {
            var group = Group(body, "Blackboard", "Hierarchy");
            var values = Note("");
            values.Tag = "Blackboard facts";
            group.Children.Add(values);
            updateBoard = () =>
            {
                var board = node.Get<Blackboard>() ?? node.Get<NavigationAgent>()?.Board;
                if (board == null || !board.IsAlive || !board.Enabled || !board.Node.ActiveInHierarchy)
                {
                    values.Text = "Board offline";
                    return;
                }
                var content = new System.Text.StringBuilder($"{board.Node.Name}    ·    {board.Facts.Length} / {Blackboard.Capacity}");
                foreach (var fact in board.Facts)
                {
                    content.AppendLine().Append(fact.Key).Append("    ");
                    content.Append(fact.Position is { } p ? $"({p.X:F1}, {p.Y:F1}, {p.Z:F1})" : $"{fact.Number:G5}");
                    if (fact.SecondsLeft > 0) content.Append($"    ·    {fact.SecondsLeft:F1} s");
                }
                values.Text = content.ToString();
            };
        }
        bool updating = false;
        var animator = node?.Get<AnimationPlayer>();
        if (animator != null && animator.Duration > 0)
        {
            var timeline = Group(body, "Animation preview", "Scene");
            seek = new Slider { Tag = "Animation time", Minimum = 0, Maximum = animator.Duration, Value = animator.Time };
            seek.ValueChanged += (_, _) =>
            {
                if (updating || !animator.IsAlive) return;
                animator.Pause(true);
                animator.Seek(seek.Value);
                session.Redraw();
            };
            timeline.Children.Add(seek);
            if (animator.Blending) updateBlend = PreviewBlend(timeline, animator);
            timeline.Children.Add(ActionButton("Play / pause clip", () =>
            {
                if (animator.Time == animator.Duration) animator.Seek(0);
                animator.Pause(animator.Playing);
            }));
        }
        Slider? morph = null;
        MorphChannel? channel = null;
        if (animator != null && animator.Morphs.Count > 0)
        {
            var list = animator.Morphs.Values.ToArray();
            var group = Group(body, "Blend shapes", "Scene");
            channel = list[0];
            morph = new Slider { Minimum = 0, Maximum = 1, Value = channel.Weight, Tag = "Morph weight" };
            group.Children.Add(Choice(list.Select(c => c.Name).ToArray(), 0, i =>
            {
                channel = list[i];
                updating = true;
                morph.Value = channel.Weight;
                updating = false;
            }));
            morph.ValueChanged += (_, _) =>
            {
                if (updating || !animator.IsAlive) return;
                channel.Override((float)morph.Value);
                animator.ApplySkin();
                session.Redraw();
            };
            group.Children.Add(Field("Weight", morph));
            group.Children.Add(ActionButton("Use clip weight", () =>
            {
                channel.Reset();
                animator.ApplySkin();
                session.Redraw();
            }));
        }
        var source = node?.Get<AudioSource>();
        Slider? audioTime = null;
        if (source != null && source.Sound != Guid.Empty)
        {
            var audio = Group(body, "Audio preview", "Bolt");
            audioTime = new Slider { Minimum = 0, Maximum = 1, Tag = "Audio time" };
            audioTime.ValueChanged += (_, _) =>
            {
                if (!updating && source.Playing) source.Seek(audioTime.Value * source.Duration);
            };
            audio.Children.Add(audioTime);
            audio.Children.Add(ActionButton("Play / stop sound", () => session.Guard(() =>
            {
                if (source.Playing) source.Stop();
                else source.Play();
            })));
        }
        if (node?.Get<NavigationGrid>() is { } grid)
        {
            rows.Children.Add(ActionButton("Update changed areas", () => session.Guard(() =>
            {
                grid.BakeChanges();
                session.Redraw();
            })));
            rows.Children.Add(ActionButton("Rebuild navigation", () => session.Guard(() =>
            {
                grid.Bake();
                session.Redraw();
            })));
        }
        var solid = node?.Get<Breakable>();
        if (solid is { Enabled: true })
        {
            rows.Children.Add(Views.EditorUI.Row(6, ActionButton("Fracture", () => session.Guard(() =>
            {
                solid.Fracture();
                session.Redraw();
            })), ActionButton("Repair", () => session.Guard(() =>
            {
                solid.Repair();
                session.Redraw();
            }))));
        }
        if (node?.Get<Cloth>() is { Enabled: true } curtain)
        {
            rows.Children.Add(Views.EditorUI.Row(6, ActionButton("Cut center", () => session.Guard(() =>
            {
                if (curtain.Imported) curtain.CutSurface(System.Numerics.Vector3.UnitX, curtain.RestCenter.X);
                else curtain.Cut(curtain.Columns / 2, 0, curtain.Columns / 2, curtain.Rows);
                session.Redraw();
            })), ActionButton("Reset cloth", () => session.Guard(() =>
            {
                curtain.Reset();
                session.Redraw();
            }))));
        }
        var cell = node?.Get<StreamingCell>();
        if (cell != null)
            rows.Children.Add(ActionButton("Retry streaming cell", () => session.Guard(cell.Retry)));
        var particles = node?.Get<ParticleEmitter>();
        if (particles != null)
            rows.Children.Add(ActionButton("Emit particles", () => session.Guard(() =>
            {
                particles.Emit(particles.Burst > 0 ? particles.Burst : 32);
                session.Redraw();
            })));
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = scene.Audio.Master };
        volume.ValueChanged += (_, _) => scene.Audio.Master = (float)volume.Value;
        var buses = Group(body, "Audio mixer", "Bolt");
        buses.Children.Add(Field("Master", volume));
        foreach (var bus in Enum.GetValues<AudioBus>())
        {
            var gain = new Slider { Minimum = 0, Maximum = 2, Value = scene.Audio.Volume(bus) };
            gain.ValueChanged += (_, _) => scene.Audio.SetVolume(bus, (float)gain.Value);
            buses.Children.Add(Field(bus.ToString(), gain));
        }
        var outputs = AudioMixer.Outputs();
        var output = Choice(["System default", .. outputs], Array.IndexOf(outputs, scene.Audio.PreferredOutput) + 1,
            i => scene.Audio.SelectOutput(i == 0 ? "" : outputs[i - 1]));
        output.Tag = "Audio output";
        buses.Children.Add(Field("Output", output));
        var layouts = Enum.GetValues<SpeakerLayout>();
        var speakers = Choice(["Stereo", "5.1 surround", "7.1 surround", "7.1.4 height", "Headphones (HRTF)"],
            scene.Audio.Headphones ? layouts.Length : Array.IndexOf(layouts, scene.Audio.PreferredLayout),
            i => scene.Audio.SelectOutput(scene.Audio.PreferredOutput,
                i == layouts.Length ? SpeakerLayout.Stereo : layouts[i], i == layouts.Length));
        speakers.Tag = "Speaker layout";
        buses.Children.Add(Field("Speakers", speakers));
        buses.Children.Add(ActionButton("Reconnect output", scene.Audio.ResetOutput));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        void Refresh()
        {
            if (session.World != scene) return;
            info.Text = $"Step {scene.Physics.Steps:N0}    ·    {scene.Physics.ActorCount} bodies    ·    {scene.Physics.JointCount} joints\n" +
                $"{scene.Audio.Voices} voices    ·    {session.Assets.ResidentBytes / 1048576.0:F2} MB assets";
            if (scene.EntityCount > 0)
                info.Text += $"\n{scene.EntityCount:N0} entities    ·    {scene.Entities.Chunks} chunks    ·    {scene.Entities.ReservedBytes / 1048576.0:F2} MB";
            if (node?.Get<Toy3D.Gameplay.WaveField>() is { } field)
                info.Text += $"\nWave field    ·    {field.LastChunks} chunks    ·    {field.LastWorkers} lanes";
            if (scene.Audio.MixerThreadId != 0)
                info.Text += $"\nAudio thread {scene.Audio.MixerThreadId}    ·    {scene.Audio.MixedFrames / (double)AudioMixer.SampleRate:F1} s mixed";
            if (scene.Audio.ActiveLayout is { } format) info.Text += $"    ·    {(int)format} ch";
            if (scene.Audio.Headphones) info.Text += "    ·    HRTF";
            if (scene.Streaming.Count > 0)
                info.Text += $"\n{scene.Streaming.Loaded} / {scene.Streaming.Count} cells    ·    {scene.Streaming.Pending} pending";
            if (cell != null) info.Text += $"\n{cell.State}    ·    {cell.Error ?? cell.Instance?.Name ?? "Streaming cell"}";
            if (solid != null)
                info.Text += solid.Broken ? $"\nFractured    ·    {scene.Physics.CollisionMeshCount} collision meshes in scene"
                    : $"\n{(solid.Imported ? "Solid mesh" : "Box")}    ·    {solid.Threshold:F1} N·s threshold";
            if (solid is { PreparedBytes: > 0 })
                info.Text += $"\nPrepared mesh buffers    ·    {solid.PreparedBytes / 1024.0:F1} KB";
            if (node?.Get<Cloth>() is { } cloth)
            {
                info.Text += $"\nCloth    ·    {cloth.Positions.Length} points    ·    {cloth.TornEdges} torn edges";
                if (cloth.SelfDistance > 0) info.Text += $"\n{cloth.SelfContacts} contacts    ·    {cloth.SelfCandidates} tests";
            }
            if (node?.Get<FullBodyIK>() is { } rig)
                info.Text += $"\nIK    ·    {rig.ActiveGoals} goals    ·    {rig.JointCount} joints    ·    {rig.IterationsUsed} iterations" +
                    $"\nMax error    {rig.PositionError * 1000:F2} mm    ·    {float.RadiansToDegrees(rig.RotationError):F2}°";
            if (node?.Get<TwoBoneIK>() is { GroundFoot: true } foot)
                info.Text += foot.PlantedOn is { IsAlive: true } floor
                    ? $"\nFoot on {floor.Node.Name}    ·    {foot.ContactPoint.Y:F3} m"
                    : "\nFoot free";
            if (node?.Get<NavigationAgent>() is { } agent)
            {
                info.Text += $"\n{agent.State}    ·    {agent.Path.Count} path points";
                if (agent.Crossings.Count != 0 || agent.CompletedLinks != 0)
                    info.Text += $"\n{(agent.Traversing ? "Crossing" : "Routing")}    ·    {agent.CompletedLinks} links completed";
            }
            if (node?.Get<NavigationGrid>() is { } nav)
            {
                info.Text += $"\n{scene.Navigation.Surfaces} surfaces    ·    {scene.Navigation.Connections} directed links";
                info.Text += $"\n{nav.Walkable:N0} walkable cells";
                if (nav.Mode == NavigationMode.Polygons) info.Text += $"    ·    {nav.PolygonCount:N0} polygons";
                info.Text += $"\nLast bake    ·    {nav.LastSampled:N0} columns    ·    {nav.LastChanged:N0} changes";
                if (nav.AutoJumpDistance > 0)
                    info.Text += $"\nJump candidates    {nav.GeneratedJumps.Length}" + (nav.JumpLimitReached ? "    ·    limit reached" : "");
                if (nav.TileCount > 0) info.Text += $"\nRebuilt tiles    {nav.LastRebuiltTiles} / {nav.TileCount}";
            }
            if (particles != null)
            {
                info.Text += particles.UsesGpu ? $"\nGPU    ·    {particles.GpuSlots:N0} / {particles.Capacity:N0} particle slots" :
                    $"\nCPU    ·    {particles.Live.Length:N0} / {particles.Capacity:N0} particles" +
                    $"\nParticle pool    ·    {particles.CpuParticleBytes / 1024.0:F1} KB";
                if (particles.NodeCount > 0)
                    info.Text += $"\nGraph    ·    {particles.SpawnInstructions} spawn    ·    {particles.UpdateInstructions} update" +
                        (particles.UsesGpu ? "" : $"    ·    {particles.GraphParticleBytes / 1024.0:F1} KB columns");
            }
            if (node?.Get<Vehicle>() is { } car) info.Text += $"\n{car.Speed * 3.6f:F1} km/h    ·    {car.GroundedWheels} wheels grounded";
            updating = true;
            if (audioTime != null && source != null)
            {
                audioTime.IsEnabled = source.Playing;
                if (!audioTime.IsPointerOver) audioTime.Value = source.Playing ? source.Time / source.Duration : 0;
                info.Text += $"\n{source.Time:F1} / {source.Duration:F1} s    ·    {source.BufferedBytes / 1024.0:F1} KB PCM";
                if (source.Occluded) info.Text += "    ·    Occluded";
                if (source.StarvedFrames > 0) info.Text += $"\n{source.StarvedFrames * 1000.0 / AudioMixer.SampleRate:F1} ms waiting for stream";
            }
            if (channel != null && morph != null && !morph.IsPointerOver) morph.Value = channel.Weight;
            if (animator != null && seek != null && !seek.IsPointerOver)
            {
                seek.Maximum = animator.Duration;
                seek.Value = animator.Time;
            }
            updateBlend?.Invoke();
            updateTree?.Invoke();
            updateBoard?.Invoke();
            updating = false;
        }
        timer.Tick += (_, _) => Refresh();
        body.AttachedToVisualTree += (_, _) => { Refresh(); timer.Start(); };
        body.DetachedFromVisualTree += (_, _) => timer.Stop();
        return body;
    }
}
