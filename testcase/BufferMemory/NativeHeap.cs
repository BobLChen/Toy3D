using System.Runtime.InteropServices;

// VMA 3.4 passes null callbacks to the internal virtual-block data structures. Observe the CRT heap instead.
internal static partial class NativeHeap
{
    [StructLayout(LayoutKind.Sequential)]
    private struct HeapSummaryInfo
    {
        public uint Size;
        public nuint Allocated;
        public nuint Committed;
        public nuint Reserved;
        public nuint MaxReserve;
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetProcessHeap();

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int HeapSummary(nint heap, uint flags, ref HeapSummaryInfo info);

    public static unsafe long? AllocatedBytes()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)) return null;
        var info = new HeapSummaryInfo { Size = (uint)sizeof(HeapSummaryInfo) };
        return HeapSummary(GetProcessHeap(), 0, ref info) != 0 ? (long)info.Allocated : null;
    }
}
