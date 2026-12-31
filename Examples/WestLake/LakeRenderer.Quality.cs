using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Scenes;
using F = Toy3D.Scenes.RenderFeature;

namespace WestLake;

internal sealed partial class LakeRenderer
{
    internal const int PerPage = 6;
    internal static readonly string[] Pages = ["天空与雾", "光影材质", "湖水天气", "镜头色彩", "渲染性能"];
    internal static readonly string[] Presets = ["流畅", "均衡", "精致"];
    internal static readonly string[] Hours = ["午后", "落日", "月夜", "晨曦"];
    internal static readonly string[] Skies = ["晴天", "烟雨", "落雪"];

    // A preset sets a baseline. Individual switches can always override it.
    internal readonly record struct Setting(string Option, string Label, string Hint, F Feature, int Minimum = 0);
    internal static readonly Setting[] Features =
    [
        new("sky", "大气散射", "随日照角度改变天空与环境光", F.AtmosphericScattering),
        new("rayleigh", "瑞利散射", "渲染晴空的蓝色与远山的冷色", F.Rayleigh),
        new("mie", "米氏散射", "表现太阳周围的柔光和薄霭", F.Mie),
        new("clouds", "体积云与云影", "云层随风移动，在地面投下柔和阴影", F.VolumetricCloud, 1),
        new("fog", "体积雾", "让日光穿过薄雾，宫灯在雾中泛光", F.VolumetricFog, 1),
        new("mist", "湖面低雾", "让贴近水面的雾气向上逐渐消散", F.HeightFog),

        new("lights", "宫灯与景观灯", "点亮堤岸、亭榭、游船与保俶塔", F.None),
        new("rt", "硬件光线追踪", "追踪光线，计算阴影、遮蔽与间接光", F.RayTracing, 2),
        new("gi", "全局光照", "让反射的光线照亮背光面", F.GI, 1),
        new("ao", "环境光遮蔽", "加强墙角和石阶接触处的明暗层次", F.RTAO),
        new("ibl", "环境光照", "用天空颜色照亮场景和反光表面", F.IBL),
        new("pbr", "物理材质  PBR", "按粗糙度与金属度区分石材、木料和铜", F.PBR),

        new("ssr", "屏幕空间反射  SSR", "在水面与湿润地面映出屏幕内的景物", F.SSR, 1),
        new("fft", "细浪  FFT", "模拟湖面交叠的细碎波纹", F.FFTOcean, 1),
        new("waves", "涌浪", "让水面形成舒缓起伏的长波", F.GerstnerWave),
        new("underwater", "水下光照", "模拟水下的光线衰减与焦散", F.Underwater),
        new("weather", "天气效果", "显示雨中的湿石、涟漪或雪天积雪", F.Weather),
        new("particles", "雨雪粒子", "在烟雨和落雪天气中显示雨丝与雪花", F.GPUParticle),

        new("bloom", "泛光  Bloom", "在宫灯与水面高光周围形成柔和光晕", F.Bloom),
        new("flare", "镜头光晕", "面向太阳时显示镜头内部的反射", F.LensFlare, 2),
        new("grade", "色彩分级", "调节画面的冷暖、饱和度与对比度", F.ColorGrading),
        new("exposure", "自动曝光", "随视野中的亮度变化调节曝光", F.AutoExposure, 3),
        new("vignette", "暗角", "轻微压暗画面边缘", F.Vignette, 1),
        new("blur", "运动模糊", "快速转动视角时表现运动轨迹", F.MotionBlur, 3),

        new("taa", "时域抗锯齿  TAA", "利用连续帧稳定树冠和栏杆边缘", F.TAA),
        new("sharpen", "细节锐化", "在抗锯齿后恢复细微纹理", F.Sharpen, 1),
        new("gpu", "GPU 间接绘制", "由显卡筛选并提交可见网格", F.GPUDriven),
        new("hiz", "层次遮挡剔除  Hi-Z", "利用分层深度跳过被完全遮挡的物体", F.HiZ),
        new("pvs", "潜在可见集  PVS", "复用当前区域的地形遮挡结果", F.PVS),
        new("cascades", "级联阴影  CSM", "提高光栅阴影精度，近处优先使用光追阴影", F.CSM, 1),
    ];

    public int Preset { get; private set; }
    public bool Custom
    {
        get
        {
            foreach (var item in Features)
                if (Enabled(item.Feature) != (item.Minimum <= Preset)) return true;
            return false;
        }
    }
    public bool PreferencesChanged { get; private set; }

    public bool Enabled(F feature) => feature == F.None ? _lamps : _coast.IsEnabled(feature);
    public void Toggle(F feature) => Set(feature, !Enabled(feature));

    public void Set(F feature, bool enabled)
    {
        if (feature == F.None) _lamps = enabled;
        else _coast.SetFeature(feature, enabled);
        switch (feature)
        {
            case F.GI: _coast.SetFeature(F.SSGI, enabled); break;
            case F.RTAO: _lighting.Occlusion = enabled ? AmbientOcclusion.RayTraced : AmbientOcclusion.Off; break;
            case F.ColorGrading: _coast.SetFeature(F.LUT, enabled); break;
            case F.HiZ: _coast.OcclusionCulling = enabled; break;
        }
        _reset = PreferencesChanged = true;
    }

    public void ApplyPreset(int preset)
    {
        if ((uint)preset >= Presets.Length) throw new ArgumentOutOfRangeException(nameof(preset));
        Preset = preset;
        foreach (var item in Features) Set(item.Feature, preset >= item.Minimum);
        _sky.CloudSteps = preset switch { 0 => 10, 1 => 16, _ => 28 };
        _sky.FogSteps = preset switch { 0 => 6, 1 => 12, _ => 20 };
        _lighting.OcclusionSamples = preset == 2 ? 4 : 2;
    }

    private sealed record Preferences(int Version, int Preset, string[] Disabled);

    public void StorePreferences(string file)
    {
        var disabled = Features.Where(s => !Enabled(s.Feature)).Select(s => s.Option).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        ProjectPaths.WriteAtomic(file, JsonSerializer.SerializeToUtf8Bytes(new Preferences(1, Preset, disabled)));
        PreferencesChanged = false;
    }

    public void RestorePreferences(string file)
    {
        var state = JsonSerializer.Deserialize<Preferences>(ProjectPaths.ReadBytes(file, 16384));
        if (state is not { Version: 1, Disabled: not null } || (uint)state.Preset >= Presets.Length ||
            state.Disabled.Length > Features.Length || state.Disabled.Any(key => !Features.Any(s => s.Option == key)))
            throw new InvalidDataException("Invalid graphics settings.");
        ApplyPreset(state.Preset);
        foreach (var item in Features) Set(item.Feature, !state.Disabled.Contains(item.Option));
        PreferencesChanged = false;
    }
}
