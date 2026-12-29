using System;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Toy3D.Scripts;

public static class QuickActions
{
    public static Control Build(Action<decimal> rotate, Action reset)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 5 };
        AddButton("−15°", () => rotate(-15));
        AddButton("+15°", () => rotate(15));
        AddButton("Reset", reset);
        return row;

        void AddButton(string label, Action action)
        {
            var button = new Button
            {
                Classes = { "flat" },
                Content = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            button.Click += (_, _) => action();
            Grid.SetColumn(button, row.Children.Count);
            row.Children.Add(button);
        }
    }
}
