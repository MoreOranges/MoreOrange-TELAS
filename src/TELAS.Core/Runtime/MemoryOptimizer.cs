using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TELAS.Core.Runtime;

public sealed record MemoryTrimResult(long BeforeBytes, long AfterBytes)
{
    public double BeforeMb => BeforeBytes / (1024.0 * 1024.0);
    public double AfterMb => AfterBytes / (1024.0 * 1024.0);
    public double FreedMb => Math.Max(0, BeforeBytes - AfterBytes) / (1024.0 * 1024.0);
}

/// <summary>
/// Reduces the TELAS launcher's physical memory footprint once TELA-WebUI is running,
/// and recommends a safe default --vram-budget based on detected GPU VRAM.
/// </summary>
public static class MemoryOptimizer
{
    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static long GetCurrentWorkingSetBytes()
    {
        using var proc = Process.GetCurrentProcess();
        return proc.WorkingSet64;
    }

    public static double GetCurrentWorkingSetMb() =>
        GetCurrentWorkingSetBytes() / (1024.0 * 1024.0);

    public static MemoryTrimResult TrimWorkingSet()
    {
        long before = GetCurrentWorkingSetBytes();

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var proc = Process.GetCurrentProcess();
                EmptyWorkingSet(proc.Handle);
            }
            catch
            {
                // Best-effort OS working-set trim.
            }
        }

        long after = GetCurrentWorkingSetBytes();
        return new MemoryTrimResult(before, after);
    }

    /// <summary>
    /// Recommends a TELA --vram-budget value from detected GPU VRAM (in MiB),
    /// using slight tolerances so 8 GB / 12 GB / 16 GB laptop GPUs map cleanly.
    /// </summary>
    public static string RecommendVramBudget(int? vramMiB)
    {
        if (vramMiB is null or <= 0) return "16gb";
        if (vramMiB >= 15500) return "16gb";
        if (vramMiB >= 11500) return "12gb";
        if (vramMiB >= 7500) return "8gb";
        return "6gb";
    }
}
