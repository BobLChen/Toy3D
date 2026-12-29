using Avalonia.Controls;

namespace Toy3D.Editor.Theme;

internal static class EditorTypography
{
    private enum Size { Small = 11, Medium = 12, Large = 13 }

    public static void Configure(MenuItem menu, IResourceDictionary resources, string? settingsDirectory, Action<string> warn)
    {
        var file = string.IsNullOrEmpty(settingsDirectory) ? null : Path.Combine(settingsDirectory, "font-size.txt");
        var current = Load(file, warn);
        Apply(resources, current);
        foreach (var size in Enum.GetValues<Size>())
        {
            var item = new MenuItem
            {
                Header = $"{size} ({(int)size})",
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "EditorFontSize",
                IsChecked = size == current,
            };
            item.Click += (_, _) =>
            {
                foreach (var option in menu.Items.OfType<MenuItem>()) option.IsChecked = option == item;
                if (size == current) return;
                current = size;
                Apply(resources, size);
                if (file == null) return;
                try
                {
                    Directory.CreateDirectory(settingsDirectory!);
                    File.WriteAllText(file, size.ToString());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warn("Font size changed for this session only. Could not save the preference.");
                }
            };
            menu.Items.Add(item);
        }
    }

    private static Size Load(string? file, Action<string> warn)
    {
        if (file == null || !File.Exists(file)) return Size.Small;
        try
        {
            if (new FileInfo(file).Length <= 32 && Enum.TryParse<Size>(File.ReadAllText(file), out var size) &&
                Enum.IsDefined(size)) return size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn("Could not read the font preference. Using the default size.");
        }
        return Size.Small;
    }

    private static void Apply(IResourceDictionary resources, Size size)
    {
        double body = (int)size;
        resources["EditorFontSize"] = body;
        resources["DockFontSizeNormal"] = body;
        resources["SectionFontSize"] = body + 1;
        resources["ObjectNameFontSize"] = body + 2;
        resources["CodeFontSize"] = body + 1;
        resources["CodeLineHeight"] = body + 5;
    }
}
