using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TELAS.Core.SystemCheck;

public interface IHardwareProbe
{
    HardwareSnapshot Capture(string targetPath);
}

public sealed partial class WindowsHardwareProbe : IHardwareProbe
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [GeneratedRegex(@"CUDA(?:\s+UMD)?\s+Version:\s*(\d+\.\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CudaHeaderRegex();

    public HardwareSnapshot Capture(string targetPath)
    {
        string normalizedPath = string.IsNullOrWhiteSpace(targetPath)
            ? Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\"
            : Path.GetFullPath(targetPath);

        string? warning = null;
        long totalRamMiB = GetTotalRamMiB();
        long freeDiskBytes = GetFreeDiskBytes(normalizedPath, ref warning);
        var allDrives = ProbeAllFixedDrives(ref warning);
        var gpus = ProbeGpus(ref warning);

        return new HardwareSnapshot(
            OsDescription: RuntimeInformation.OSDescription.Trim(),
            IsWindows64Bit: OperatingSystem.IsWindows() && Environment.Is64BitOperatingSystem,
            TotalRamMiB: totalRamMiB,
            Gpus: gpus,
            TargetPath: Path.GetPathRoot(normalizedPath) ?? normalizedPath,
            FreeDiskBytes: freeDiskBytes,
            ProbeWarning: warning,
            AllDrives: allDrives);
    }

    private static long GetTotalRamMiB()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref status))
        {
            return (long)(status.ullTotalPhys / (1024UL * 1024UL));
        }
        return 0;
    }

    private static long GetFreeDiskBytes(string path, ref string? warning)
    {
        try
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrWhiteSpace(root)) return 0;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : 0;
        }
        catch (Exception ex)
        {
            warning = AppendWarning(warning, $"读取磁盘空间失败：{ex.Message}");
            return 0;
        }
    }

    private static List<DriveSpaceInfo> ProbeAllFixedDrives(ref string? warning)
    {
        var drives = new List<DriveSpaceInfo>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                drives.Add(new DriveSpaceInfo(d.Name, d.AvailableFreeSpace, d.TotalSize));
            }
        }
        catch (Exception ex)
        {
            warning = AppendWarning(warning, $"枚举磁盘列表失败：{ex.Message}");
        }
        return drives;
    }

    private static IReadOnlyList<GpuInfo> ProbeGpus(ref string? warning)
    {
        var nvidiaGpus = ProbeNvidiaSmi();
        if (nvidiaGpus.Count > 0) return nvidiaGpus;

        // Fallback to Windows CIM only when nvidia-smi is unavailable, to report non-NVIDIA GPU names.
        var cimGpus = ProbeVideoControllersViaPowerShell(ref warning);
        return cimGpus;
    }

    private static List<GpuInfo> ProbeNvidiaSmi()
    {
        var result = new List<GpuInfo>();
        try
        {
            string? cudaVersion = null;
            var headerOutput = RunProcess("nvidia-smi.exe", "", timeoutMs: 5000);
            if (!string.IsNullOrWhiteSpace(headerOutput))
            {
                var match = CudaHeaderRegex().Match(headerOutput);
                if (match.Success) cudaVersion = match.Groups[1].Value;
            }

            var csvOutput = RunProcess(
                "nvidia-smi.exe",
                "--query-gpu=name,memory.total,driver_version --format=csv,noheader,nounits",
                timeoutMs: 5000);

            if (string.IsNullOrWhiteSpace(csvOutput)) return result;

            foreach (var rawLine in csvOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split(',');
                if (parts.Length < 3) continue;

                string name = parts[0].Trim();
                int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int vramMiB);
                string driverVersion = parts[2].Trim();

                result.Add(new GpuInfo(
                    Name: name,
                    IsNvidia: true,
                    VramMiB: vramMiB,
                    DriverVersion: driverVersion,
                    CudaVersion: cudaVersion));
            }
        }
        catch
        {
            // nvidia-smi not found or failed; caller will fall back to Win32_VideoController.
        }
        return result;
    }

    private static List<GpuInfo> ProbeVideoControllersViaPowerShell(ref string? warning)
    {
        var result = new List<GpuInfo>();
        try
        {
            var output = RunProcess(
                "powershell.exe",
                "-NoProfile -NonInteractive -Command \"Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name + '|' + $_.AdapterRAM }\"",
                timeoutMs: 8000);

            if (string.IsNullOrWhiteSpace(output)) return result;

            foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split('|');
                string name = parts[0].Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;

                int vramMiB = 0;
                if (parts.Length > 1 &&
                    long.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes) &&
                    bytes > 0)
                {
                    vramMiB = (int)(bytes / (1024L * 1024L));
                }

                bool isNvidia = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
                result.Add(new GpuInfo(
                    Name: name,
                    IsNvidia: isNvidia,
                    VramMiB: vramMiB,
                    DriverVersion: null,
                    CudaVersion: null));
            }
        }
        catch (Exception ex)
        {
            warning = AppendWarning(warning, $"读取显卡信息失败：{ex.Message}");
        }
        return result;
    }

    private static string? RunProcess(string fileName, string arguments, int timeoutMs)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        if (!process.Start()) return null;
        string stdout = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            return null;
        }
        return process.ExitCode == 0 ? stdout : null;
    }

    private static string AppendWarning(string? existing, string addition) =>
        string.IsNullOrWhiteSpace(existing) ? addition : $"{existing}; {addition}";
}
