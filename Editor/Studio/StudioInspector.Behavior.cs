using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private void BehaviorTree(StackPanel body, NavigationAgent agent)
    {
        if (agent.StepCount == 0)
        {
            var create = ActionButton("Create behavior tree", () => Studio.Edit(_ =>
                agent.SetTree(BehaviorStep.Default())), "Plus");
            create.Tag = "Create behavior tree";
            body.Children.Add(create);
            return;
        }

        var reset = IconButton("Reset", "Use built-in plan", () => Studio.Edit(_ => agent.SetTree()));
        var rows = Group(body, "Behavior tree", "Hierarchy", reset);
        rows.Tag = "Behavior outline";
        var steps = agent.GetTree();
        int End(int start)
        {
            int next = start + 1;
            while (next < steps.Length && steps[next].Depth > steps[start].Depth) next++;
            return next;
        }
        void Change(Action<List<BehaviorStep>> update) => Studio.Edit(_ =>
        {
            var list = steps.ToList();
            update(list);
            agent.SetTree(list.ToArray());
        });

        for (int i = 0; i < steps.Length; i++)
        {
            int at = i, end = End(at), length = end - at;
            var step = steps[at];
            int depth = step.Depth;
            var types = Enum.GetValues<AgentTask>().Where(op =>
                new BehaviorStep(op, depth).Branch == step.Branch).ToArray();
            var choice = Choice(types.Select(op => Words(op.ToString())).ToArray(), Array.IndexOf(types, step.Task),
                j => Change(list => list[at] = new(types[j], depth,
                    types[j] switch
                    {
                        AgentTask.Wait or AgentTask.NumberAtLeast or AgentTask.WriteNumber => 1,
                        AgentTask.WithinRange or AgentTask.Flee => 4, AgentTask.ReportTarget => 3, _ => 0,
                    }, new BehaviorStep(types[j], depth).Keyed ? types[j] is AgentTask.NumberAtLeast or AgentTask.WriteNumber
                        ? "alert" : "target" : "")));
            choice.Tag = $"Behavior step {at}";
            Grid.SetColumn(choice, 1);
            var more = IconButton("More", "Edit branch and priority", () => { });
            more.Tag = $"Behavior menu {at}";
            Grid.SetColumn(more, 3);
            List<MenuItem> items = [];
            if (step.Branch && depth < NavigationAgent.MaxDepth && steps.Length < NavigationAgent.MaxSteps)
                items.Add(Item("Add child", () => Change(list => list.Insert(end, new(AgentTask.Idle, depth + 1)))));
            if (at > 0)
            {
                int previous = at - 1;
                while (steps[previous].Depth > depth) previous--;
                bool up = steps[previous].Depth == depth;
                bool down = end < steps.Length && steps[end].Depth == depth;
                if (up) items.Add(Item("Move up", () => Change(list =>
                {
                    list.RemoveRange(at, length);
                    list.InsertRange(previous, steps[at..end]);
                })));
                if (down) items.Add(Item("Move down", () => Change(list =>
                {
                    int after = End(end);
                    list.RemoveRange(end, after - end);
                    list.InsertRange(at, steps[end..after]);
                })));
                if (steps.Length < NavigationAgent.MaxSteps && steps[at..end].Max(s => s.Depth) < NavigationAgent.MaxDepth)
                    items.Add(Item("Wrap in sequence", () => Change(list =>
                    {
                        for (int j = at; j < end; j++) list[j] = steps[j] with { Depth = steps[j].Depth + 1 };
                        list.Insert(at, new(AgentTask.Sequence, depth));
                    })));
                if (step.Branch)
                    items.Add(Item("Promote children", () => Change(list =>
                    {
                        for (int j = at + 1; j < end; j++) list[j] = steps[j] with { Depth = steps[j].Depth - 1 };
                        list.RemoveAt(at);
                    })));
                if (up || down)
                    items.Add(Item(step.Branch ? "Remove branch" : "Remove step", () => Change(list => list.RemoveRange(at, length))));
            }
            more.IsEnabled = items.Count != 0;
            Menu(more, items);
            var mark = SmallIcon(step.Branch ? "Hierarchy" : "Bolt", step.Branch ? Highlight : Green);
            mark.VerticalAlignment = VerticalAlignment.Center;
            var line = new Grid
            {
                ColumnDefinitions = new("18,*,Auto,Auto"), ColumnSpacing = 3, Margin = new(depth * 9, 0, 0, 0),
                Children = { mark, choice, more },
            };
            if (step.Parameter)
            {
                var input = Input(step.Value.ToString("G", CultureInfo.InvariantCulture), text => Change(list =>
                    list[at] = step with { Value = double.Parse(text, CultureInfo.InvariantCulture) }));
                input.Width = 52;
                input.Tag = $"Behavior value {at}";
                ToolTip.SetTip(input, step.Task switch
                {
                    AgentTask.Wait => "Seconds", AgentTask.ReportTarget => "Seconds until expiry (0 keeps the report)",
                    AgentTask.WriteNumber => "Value", AgentTask.NumberAtLeast => "Minimum value", _ => "Metres",
                });
                Grid.SetColumn(input, 2);
                line.Children.Add(input);
            }
            rows.Children.Add(line);
            if (step.Keyed)
            {
                var key = Input(step.Key, text => Change(list => list[at] = step with { Key = text }));
                key.Tag = $"Behavior key {at}";
                key.MaxLength = 48;
                key.Margin = new(depth * 9, 0, 0, 3);
                rows.Children.Add(Field("Board key", key));
            }
        }
        if (steps.Any(s => s.Keyed) && agent.Board == null)
            rows.Children.Add(Note("Choose an active Blackboard node above to share reports with other agents."));
        rows.Children.Add(Note("Top to bottom priority. Use the row menu to add, wrap or reorder steps. Play to inspect decisions."));
    }

    private static Action ObserveTree(StackPanel body, NavigationAgent agent)
    {
        var group = Group(body, "Behavior tree", "Hierarchy");
        group.Tag = "Behavior monitor";
        var steps = agent.GetTree();
        var labels = new TextBlock[steps.Length];
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            string unit = step.Task switch
            {
                AgentTask.Wait or AgentTask.ReportTarget => " s",
                AgentTask.WriteNumber or AgentTask.NumberAtLeast => "", _ => " m",
            };
            string suffix = (step.Keyed ? $"  {step.Key}" : "") + (step.Parameter ? $"  {step.Value:G3}{unit}" : "");
            var name = Label(Words(step.Task.ToString()) + suffix);
            name.Foreground = step.Branch ? Highlight : Text;
            name.Margin = new(step.Depth * 13, 0, 0, 0);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var state = labels[i] = Label("—");
            state.Tag = $"Behavior state {i}";
            Grid.SetColumn(state, 1);
            group.Children.Add(new Grid { ColumnDefinitions = new("*,Auto"), Children = { name, state } });
        }
        return () =>
        {
            var trace = agent.Trace;
            for (int i = 0; i < labels.Length; i++)
                (labels[i].Text, labels[i].Foreground) = (i < trace.Length ? trace[i] : null) switch
                {
                    BehaviorStatus.Success => ("Success", Green),
                    BehaviorStatus.Failure => ("Failed", Red),
                    BehaviorStatus.Running => ("Running", Amber),
                    _ => ("—", Muted),
                };
        };
    }
}
