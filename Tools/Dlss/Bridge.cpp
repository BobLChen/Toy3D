// Thin Vulkan interop for the optional NVIDIA NGX SDK. No SDK binaries are stored in Git.
// This software contains source code provided by NVIDIA Corporation.
#include <vulkan/vulkan.h>
#include <nvsdk_ngx_helpers_vk.h>
#include <new>
#include <cstdio>
#include <cstdlib>

static void NVSDK_CONV Log(const char* message, NVSDK_NGX_Logging_Level, NVSDK_NGX_Feature)
{
    std::fprintf(stderr, "[NGX] %s\n", message);
}

struct Session
{
    VkDevice device{};
    NVSDK_NGX_Parameter* params{};
    NVSDK_NGX_Handle* feature{};
};

struct Image
{
    VkImage image;
    VkImageView view;
    VkFormat format;
    uint32_t width, height;
};

extern "C" __declspec(dllexport) void DlssClose(Session* s)
{
    if (!s) return;
    if (s->feature) NVSDK_NGX_VULKAN_ReleaseFeature(s->feature);
    if (s->params) NVSDK_NGX_VULKAN_DestroyParameters(s->params);
    if (s->device) NVSDK_NGX_VULKAN_Shutdown1(s->device);
    delete s;
}

extern "C" __declspec(dllexport) unsigned DlssOpen(VkInstance instance, VkPhysicalDevice gpu, VkDevice device,
    const wchar_t* path, const wchar_t* cache, Session** output)
{
    *output = nullptr;
    auto* s = new (std::nothrow) Session;
    if (!s) return NVSDK_NGX_Result_Fail;
    NVSDK_NGX_FeatureCommonInfo info{};
    info.PathListInfo = { &path, 1 };
    char* logging = nullptr;
    size_t size = 0;
    if (_dupenv_s(&logging, &size, "TOY3D_NGX_LOG") == 0 && logging && logging[0] == '1')
    {
        info.LoggingInfo.LoggingCallback = Log;
        info.LoggingInfo.MinimumLoggingLevel = NVSDK_NGX_LOGGING_LEVEL_VERBOSE;
    }
    std::free(logging);
    auto result = NVSDK_NGX_VULKAN_Init_with_ProjectID("de9457e1-a34e-4f3e-8b75-2b3b765ab57d",
        NVSDK_NGX_ENGINE_TYPE_CUSTOM, "Toy3D 1", cache, instance, gpu, device,
        vkGetInstanceProcAddr, vkGetDeviceProcAddr, &info);
    if (NVSDK_NGX_SUCCEED(result))
    {
        s->device = device;
        result = NVSDK_NGX_VULKAN_GetCapabilityParameters(&s->params);
        if (NVSDK_NGX_SUCCEED(result))
        {
            int available = 0;
            result = s->params->Get(NVSDK_NGX_Parameter_SuperSampling_Available, &available);
            if (NVSDK_NGX_SUCCEED(result) && !available)
            {
                int status = 0;
                s->params->Get(NVSDK_NGX_Parameter_SuperSampling_FeatureInitResult, &status);
                result = status ? NVSDK_NGX_Result(status) : NVSDK_NGX_Result_FAIL_FeatureNotSupported;
            }
        }
    }
    if (NVSDK_NGX_FAILED(result)) DlssClose(s);
    else *output = s;
    return result;
}

extern "C" __declspec(dllexport) unsigned DlssResolve(Session* s, VkCommandBuffer cmd, const Image* views,
    float jitterX, float jitterY, float dt, int reset)
{
    const Image& src = views[0];
    const Image& dest = views[3];
    if (!s->feature)
    {
        NVSDK_NGX_DLSS_Create_Params params{};
        params.Feature.InWidth = src.width;
        params.Feature.InHeight = src.height;
        params.Feature.InTargetWidth = dest.width;
        params.Feature.InTargetHeight = dest.height;
        params.Feature.InPerfQualityValue = src.width == dest.width ? NVSDK_NGX_PerfQuality_Value_DLAA :
            src.width * 10u < dest.width * 6u ? NVSDK_NGX_PerfQuality_Value_MaxPerf : NVSDK_NGX_PerfQuality_Value_MaxQuality;
        params.InFeatureCreateFlags = NVSDK_NGX_DLSS_Feature_Flags_IsHDR | NVSDK_NGX_DLSS_Feature_Flags_MVLowRes |
            NVSDK_NGX_DLSS_Feature_Flags_AutoExposure;
        auto result = NGX_VULKAN_CREATE_DLSS_EXT1(s->device, cmd, 1, 1, &s->feature, s->params, &params);
        if (NVSDK_NGX_FAILED(result)) return result;
    }
    NVSDK_NGX_Resource_VK images[4]{};
    for (int i = 0; i < 4; ++i)
    {
        const auto& v = views[i];
        VkImageSubresourceRange range{};
        range.aspectMask = i == 1 ? VK_IMAGE_ASPECT_DEPTH_BIT : VK_IMAGE_ASPECT_COLOR_BIT;
        range.layerCount = range.levelCount = 1;
        images[i] = NVSDK_NGX_Create_ImageView_Resource_VK(v.view, v.image, range, v.format, v.width, v.height, i == 3);
    }
    NVSDK_NGX_VK_DLSS_Eval_Params evaluate{};
    evaluate.Feature.pInColor = &images[0];
    evaluate.pInDepth = &images[1];
    evaluate.pInMotionVectors = &images[2];
    evaluate.Feature.pInOutput = &images[3];
    evaluate.InJitterOffsetX = jitterX;
    evaluate.InJitterOffsetY = jitterY;
    evaluate.InMVScaleX = float(src.width);
    evaluate.InMVScaleY = float(src.height);
    evaluate.InReset = reset;
    evaluate.InRenderSubrectDimensions = { src.width, src.height };
    evaluate.InFrameTimeDeltaInMsec = dt;
    evaluate.InPreExposure = 1.0f;
    return NGX_VULKAN_EVALUATE_DLSS_EXT(cmd, s->feature, s->params, &evaluate);
}
