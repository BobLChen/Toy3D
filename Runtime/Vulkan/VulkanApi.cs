using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Toy3D.Vulkan;

// Fixed-size Vulkan lists stay inline without stackalloc, which would block Edit and Continue.
[StructLayout(LayoutKind.Sequential)]
internal struct NativePair<T> where T : unmanaged
{
    public T First;
    public T Second;
}

internal static unsafe class VulkanApi
{
    internal delegate Result Query<T>(uint* count, T* items) where T : unmanaged;

    public static void Check(Result result, string operation)
    {
        if (result != Result.Success)
        {
            throw new InvalidOperationException($"{operation} returned {result}.");
        }
    }

    public static T[] Enumerate<T>(string operation, Query<T> query, bool optional = false) where T : unmanaged
    {
        // The list can grow between querying the count and filling the buffer.
        var result = Result.Incomplete;
        for (var attempt = 0; attempt < 3 && result == Result.Incomplete; attempt++)
        {
            uint count = 0;
            result = query(&count, null);
            if (result != Result.Success)
            {
                continue;
            }
            if (count == 0)
            {
                return [];
            }

            var items = new T[count];
            fixed (T* list = items)
            {
                result = query(&count, list);
            }
            if (result == Result.Success)
            {
                return count == items.Length ? items : items[..(int)count];
            }
        }

        if (optional)
        {
            Console.Error.WriteLine($"[Vulkan diagnostics] {operation} returned {result}.");
            return [];
        }
        throw new InvalidOperationException($"{operation} returned {result}.");
    }

    public static HashSet<string> ReadExtensionNames(ExtensionProperties[] extensions)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var extension in extensions)
        {
            var name = Marshal.PtrToStringUTF8((nint)extension.ExtensionName);
            if (name is not null)
            {
                names.Add(name);
            }
        }
        return names;
    }
}
