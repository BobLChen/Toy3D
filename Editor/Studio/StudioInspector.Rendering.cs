using Avalonia.Controls;
using Avalonia.Layout;
using Toy3D.Scenes;
using static Toy3D.Editor.Studio.StudioUI;
using static Toy3D.Scenes.RenderFeature;
using static Toy3D.Scenes.RenderControls;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioInspector
{
    private int _renderGroup;

    private void Rendering(StackPanel body, Coast world)
    {
        var controls = new RenderControls(Studio.World, world);
        var group = Group(body, "Rendering", "Renderer", IconButton("Reset", "Return to beauty", () => Inspect(None)));
        var active = world.DebugFeature;
        var selector = Choice(FeatureGroups.Select(g => g.Name).ToArray(), _renderGroup, index =>
        {
            _renderGroup = index;
            Rebuild();
        });
        selector.Tag = "Rendering groups";
        group.Children.Add(selector);
        if (active != None)
        {
            var back = ActionButton("Exit debug  ·  " + Title(active), () => Inspect(None), "Close", true);
            back.HorizontalAlignment = HorizontalAlignment.Stretch;
            group.Children.Add(back);
            group.Children.Add(Note(Legend(active)));
        }
        foreach (var feature in FeatureGroups[_renderGroup].Features)
        {
            var toggle = Flag(Title(feature), controls.Enabled(feature), on => Studio.Edit(_ => controls.Set(feature, on)));
            if (feature == DepthOfField && Studio.World.Settings.MainCamera == null)
                toggle.IsEnabled = false;
            toggle.Tag = feature;
            var inspect = ActionButton(active == feature ? "Hide" : "Debug",
                () => Inspect(active == feature ? None : feature), primary: active == feature);
            inspect.Tag = feature;
            ToolTip.SetTip(inspect, Legend(feature));
            Grid.SetColumn(inspect, 1);
            group.Children.Add(new Grid { ColumnDefinitions = new("*,Auto"), Children = { toggle, inspect } });
        }
        if (_renderGroup is 0 or 1 or 2 && !world.Terrain)
            group.Children.Add(Note("Terrain is off. Enable Terrain on Coast for height pages, vegetation, mesh shading and terrain culling."));
        if (_renderGroup == 1)
            group.Children.Add(Note("Enable Stream With World on Mesh Renderer. Mesh Distance and Mesh Cell Size on Coast also work without terrain."));
        if (_renderGroup == 8 && controls.Effects?.Embers != true)
            group.Children.Add(Note("Enable CPU particles to emit the sparks used by Trail and Ribbon."));
        if (_renderGroup == 6 && !Studio.Document.Playing)
            group.Children.Add(Note("Use Play to advance the day and weather clock."));
        if (_renderGroup == 10)
            group.Children.Add(Note("Choose TAA, TAAU or DLSS. Clear the selection for native resolution. Frame generation adds one presentation of latency."));
        if (_renderGroup == 12)
            group.Children.Add(Note("Depth of field uses the main camera aperture and focus in Game view."));
        if (_renderGroup is 4 or 5)
            group.Children.Add(Note("Select one method. Debug previews a method without changing the selection."));
        if (_renderGroup is 3 or 4 or 5 && !world.IsEnabled(RayTracing))
            group.Children.Add(Note("Hardware rays disabled. Ray GI is off. Shadows and AO fall back to raster methods."));
        if (_renderGroup == 6 && !world.IsEnabled(RayMarching))
            group.Children.Add(Note("Clouds and volumetric fog require ray marching. Sky and height fog use analytic integration."));
        if (_renderGroup == 6 && !world.IsEnabled(AtmosphericScattering))
            group.Children.Add(Note("Enable atmospheric scattering to show the Rayleigh and Mie contributions."));
        if (_renderGroup == 8 && !world.IsEnabled(GPUParticle))
            group.Children.Add(Note("Enable GPU particles to see simulation and spray. CPU trails remain independent."));
        if (!world.IsEnabled(GPUDriven))
            group.Children.Add(Note("CPU draws active. Occlusion culling requires GPU driven draws."));

        void Inspect(RenderFeature feature) => Studio.Edit(_ => controls.Inspect(feature));
    }
}
