using Toy3D.Rendering;
using Toy3D.Scenes;

namespace Toy3D.Scripts;

/// <summary>Shared by the Editor and Player. Leave settings untouched to follow the active scene.</summary>
public sealed class ProjectRenderPipeline : RenderPipelineAsset
{
    public static readonly ProjectRenderPipeline Asset = new();

    public override RenderPipeline CreatePipeline() => new CameraPipeline();

    private sealed class CameraPipeline : RenderPipeline
    {
        public override void ConfigureCamera(SceneWorld scene, ref CameraPipelineSettings settings)
        {
            settings.ResolutionScale = System.Math.Clamp(settings.ResolutionScale, 0.5f, 1);
        }

        public override GraphTexture RecordRenderGraph(CameraGraph graph)
        {
            var color = graph.DrawScene();
            return color;
        }
    }
}
