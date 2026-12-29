#define NOMINMAX
#include <windows.h>
#include <cor.h>
#include <corprof.h>
#include <TraceLoggingProvider.h>
#include <atomic>
#include <filesystem>
#include <map>
#include <mutex>
#include <vector>
#include "Callbacks.h"

namespace
{
    constexpr GUID ProfilerId{0x92fca961, 0x9919, 0x4b45, {0x92, 0xd0, 0xd2, 0x2c, 0x7d, 0xbf, 0x03, 0xf1}};
    TRACELOGGING_DEFINE_PROVIDER(events, "RuntimeProfiling-Managed",
        (0x92fca961, 0x9919, 0x4b45, 0x92, 0xd0, 0xd2, 0x2c, 0x7d, 0xbf, 0x03, 0xf1));

    using PixEvent = void(WINAPI*)(UINT16, const void*, size_t, UINT64);
    struct Allocation
    {
        UINT_PTR key;
        SIZE_T bytes;
        ClassID type;
        ObjectID after;
    };

    // Only the opt-in managed run loads this profiler. PIX addresses are stable
    // logical intervals. A compacting GC changes the CLR address, never the key.
    class Profiler final : public Callbacks
    {
        std::atomic<ULONG> refs{1};
        ICorProfilerInfo4* info = nullptr;
        HMODULE pix = nullptr;
        PixEvent allocated = nullptr;
        PixEvent freed = nullptr;
        std::mutex gate;
        std::map<ObjectID, Allocation> live;
        UINT_PTR next = 1;
        UINT64 allocations = 0, releases = 0, collections = 0;
        std::atomic<UINT64> errors{0};

        template<typename Length>
        HRESULT Survived(ULONG count, ObjectID* before, ObjectID* after, Length* lengths)
        {
            std::lock_guard lock(gate);
            for (ULONG i = 0; i < count; ++i)
            {
                auto it = live.lower_bound(before[i]);
                for (; it != live.end() && it->first - before[i] < lengths[i]; ++it)
                {
                    it->second.after = after[i] + (it->first - before[i]);
                }
            }
            return S_OK;
        }

    public:
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** value) override
        {
            if (!value) return E_POINTER;
            *value = nullptr;
            if (id != IID_IUnknown && id != __uuidof(ICorProfilerCallback) &&
                id != __uuidof(ICorProfilerCallback2) && id != __uuidof(ICorProfilerCallback3) &&
                id != __uuidof(ICorProfilerCallback4)) return E_NOINTERFACE;
            *value = static_cast<ICorProfilerCallback4*>(this);
            AddRef();
            return S_OK;
        }

        ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
        ULONG STDMETHODCALLTYPE Release() override
        {
            ULONG count = --refs;
            if (!count) delete this;
            return count;
        }

        ~Profiler()
        {
            TraceLoggingUnregister(events);
            if (info) info->Release();
            if (pix) FreeLibrary(pix);
        }

        HRESULT STDMETHODCALLTYPE Initialize(IUnknown* runtime) override try
        {
            WCHAR path[32768]{};
            WCHAR target[32768]{};
            DWORD length = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
            DWORD targetLength = GetEnvironmentVariableW(L"RUNTIMEPROFILING_TARGET_EXE", target, ARRAYSIZE(target));
            if (!length || length >= ARRAYSIZE(path) || !targetLength || targetLength >= ARRAYSIZE(target) ||
                _wcsicmp(path, target) != 0) return E_FAIL;

            HMODULE self = nullptr;
            if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                reinterpret_cast<LPCWSTR>(&ProfilerId), &self)) return E_FAIL;
            length = GetModuleFileNameW(self, path, ARRAYSIZE(path));
            if (!length || length == ARRAYSIZE(path)) return E_FAIL;
            auto dll = std::filesystem::path(path).parent_path() / L"WinPixEventRuntime.dll";
            pix = LoadLibraryExW(dll.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
            if (!pix) return HRESULT_FROM_WIN32(GetLastError());
            allocated = reinterpret_cast<PixEvent>(GetProcAddress(pix, "PIXRecordMemoryAllocationEvent"));
            freed = reinterpret_cast<PixEvent>(GetProcAddress(pix, "PIXRecordMemoryFreeEvent"));
            if (!allocated || !freed || TraceLoggingRegister(events) != ERROR_SUCCESS) return E_FAIL;
            HRESULT hr = runtime->QueryInterface(IID_PPV_ARGS(&info));
            if (FAILED(hr)) return hr;
            return info->SetEventMask(COR_PRF_MONITOR_GC | COR_PRF_ENABLE_OBJECT_ALLOCATED |
                COR_PRF_MONITOR_OBJECT_ALLOCATED | COR_PRF_MONITOR_CLASS_LOADS);
        }
        catch (...) { return E_FAIL; }

        HRESULT STDMETHODCALLTYPE ClassLoadFinished(ClassID id, HRESULT status) override
        {
            if (FAILED(status)) return S_OK;
            ModuleID module = 0;
            mdTypeDef token = 0;
            IMetaDataImport* metadata = nullptr;
            if (SUCCEEDED(info->GetClassIDInfo(id, &module, &token)) && module && token &&
                SUCCEEDED(info->GetModuleMetaData(module, ofRead, IID_IMetaDataImport, reinterpret_cast<IUnknown**>(&metadata))) && metadata)
            {
                WCHAR name[1024]{};
                ULONG length = 0;
                if (SUCCEEDED(metadata->GetTypeDefProps(token, name, ARRAYSIZE(name), &length, nullptr, nullptr)) &&
                    length && length <= ARRAYSIZE(name))
                {
                    TraceLoggingWrite(events, "Type", TraceLoggingUInt64(id, "ClassId"), TraceLoggingWideString(name, "TypeName"));
                }
                metadata->Release();
            }
            return S_OK;
        }

        HRESULT STDMETHODCALLTYPE ObjectAllocated(ObjectID object, ClassID type) override try
        {
            SIZE_T size = 0;
            if (FAILED(info->GetObjectSize2(object, &size)) || !size)
            {
                ++errors;
                return S_OK;
            }
            std::lock_guard lock(gate);
            if (size > UINTPTR_MAX - next || !live.emplace(object, Allocation{next, size, type, object}).second)
            {
                ++errors;
                return S_OK;
            }
            allocated(1, reinterpret_cast<const void*>(next), size, type);
            next += size;
            ++allocations;
            return S_OK;
        }
        catch (...) { ++errors; return S_OK; }

        HRESULT STDMETHODCALLTYPE GarbageCollectionStarted(int count, BOOL collected[], COR_PRF_GC_REASON) override try
        {
            // Partial collections leave older generations untouched. Only objects
            // inside a collected range need a surviving/moved reference callback.
            ULONG size = 0;
            if (FAILED(info->GetGenerationBounds(0, &size, nullptr))) { ++errors; return S_OK; }
            std::vector<COR_PRF_GC_GENERATION_RANGE> ranges(size);
            if (FAILED(info->GetGenerationBounds(size, &size, ranges.data())) || size > ranges.size())
            {
                ++errors;
                return S_OK;
            }
            std::lock_guard lock(gate);
            for (ULONG i = 0; i < size; ++i)
            {
                auto& range = ranges[i];
                int generation = static_cast<int>(range.generation);
                if (generation < 0 || generation >= count || !collected[generation]) continue;
                auto it = live.lower_bound(range.rangeStart);
                for (; it != live.end() && it->first - range.rangeStart < range.rangeLength; ++it)
                {
                    it->second.after = 0;
                }
            }
            return S_OK;
        }
        catch (...) { ++errors; return S_OK; }

        HRESULT STDMETHODCALLTYPE MovedReferences2(ULONG n, ObjectID oldIds[], ObjectID ids[], SIZE_T lengths[]) override
        {
            return Survived(n, oldIds, ids, lengths);
        }

        HRESULT STDMETHODCALLTYPE SurvivingReferences2(ULONG n, ObjectID ids[], SIZE_T lengths[]) override
        {
            return Survived(n, ids, ids, lengths);
        }

        HRESULT STDMETHODCALLTYPE MovedReferences(ULONG n, ObjectID oldIds[], ObjectID ids[], ULONG lengths[]) override
        {
            return Survived(n, oldIds, ids, lengths);
        }

        HRESULT STDMETHODCALLTYPE SurvivingReferences(ULONG n, ObjectID ids[], ULONG lengths[]) override
        {
            return Survived(n, ids, ids, lengths);
        }

        HRESULT STDMETHODCALLTYPE GarbageCollectionFinished() override
        {
            std::lock_guard lock(gate);
            std::map<ObjectID, Allocation> survivors;
            UINT64 moved = 0, reclaimed = 0;
            while (!live.empty())
            {
                auto node = live.extract(live.begin());
                auto& item = node.mapped();
                if (item.after == 0)
                {
                    freed(1, reinterpret_cast<const void*>(item.key), item.bytes, item.type);
                    ++releases;
                    ++reclaimed;
                    continue;
                }
                if (item.after != node.key()) ++moved;
                node.key() = item.after;
                if (!survivors.insert(std::move(node)).inserted) ++errors;
            }
            live.swap(survivors);
            ++collections;
            TraceLoggingWrite(events, "Collection", TraceLoggingUInt64(collections, "Index"),
                TraceLoggingUInt64(moved, "Moved"), TraceLoggingUInt64(reclaimed, "Reclaimed"),
                TraceLoggingUInt64(live.size(), "Survivors"));
            return S_OK;
        }

        HRESULT STDMETHODCALLTYPE Shutdown() override
        {
            std::lock_guard lock(gate);
            TraceLoggingWrite(events, "Shutdown", TraceLoggingUInt64(allocations, "Allocations"),
                TraceLoggingUInt64(releases, "Frees"), TraceLoggingUInt64(errors.load(), "Errors"));
            return S_OK;
        }
    };

    class Factory final : public IClassFactory
    {
    public:
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** value) override
        {
            if (!value) return E_POINTER;
            *value = nullptr;
            if (id != IID_IUnknown && id != IID_IClassFactory) return E_NOINTERFACE;
            *value = static_cast<IClassFactory*>(this);
            return S_OK;
        }
        ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
        ULONG STDMETHODCALLTYPE Release() override { return 1; }
        HRESULT STDMETHODCALLTYPE LockServer(BOOL) override { return S_OK; }
        HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID id, void** value) override
        {
            if (outer) return CLASS_E_NOAGGREGATION;
            auto profiler = new(std::nothrow) Profiler();
            if (!profiler) return E_OUTOFMEMORY;
            HRESULT hr = profiler->QueryInterface(id, value);
            profiler->Release();
            return hr;
        }
    };
}

STDAPI DllGetClassObject(REFCLSID cls, REFIID id, void** value)
{
    if (cls != ProfilerId) return CLASS_E_CLASSNOTAVAILABLE;
    static Factory factory;
    return factory.QueryInterface(id, value);
}
