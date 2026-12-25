using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TELAS.Core.EnvironmentConfig;

/// <summary>
/// Manages machine-level PATH updates idempotently and broadcasts WM_SETTINGCHANGE
/// so newly opened terminals pick up installed dependencies immediately.
/// </summary>
public static class SystemPathManager
{
    private const int HwndBroadcast = 0xFFFF;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private const string EnvironmentRegPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    /// <summary>
    /// Pure helper that merges new directory entries into an existing semicolon-separated PATH string
    /// without duplicating entries (case-insensitive, trailing-slash normalized).
    /// </summary>
    public static (string MergedPath, IReadOnlyList<string> AddedEntries) MergePathEntries(
        string? existingPath,
        IEnumerable<string> entriesToAdd)
    {
        var existingList = (existingPath ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var knownNormalized = new HashSet<string>(
            existingList.Select(NormalizeEntry),
            StringComparer.OrdinalIgnoreCase);

        var added = new List<string>();
        foreach (var raw in entriesToAdd)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            string normalized = NormalizeEntry(trimmed);
            if (normalized.Length == 0 || knownNormalized.Contains(normalized)) continue;

            existingList.Add(trimmed);
            knownNormalized.Add(normalized);
            added.Add(trimmed);
        }

        return (string.Join(';', existingList), added);
    }

    public static string NormalizeEntry(string entry)
    {
        string trimmed = entry.Trim().Trim('"');
        if (trimmed.Length > 3)
        {
            trimmed = trimmed.TrimEnd('\\', '/');
        }
        return trimmed;
    }

    /// <summary>
    /// Appends directories to the machine-level PATH (requires administrator privileges)
    /// and notifies Windows Explorer / shells via WM_SETTINGCHANGE.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static (bool Changed, IReadOnlyList<string> AddedEntries) EnsureInMachinePath(IEnumerable<string> directories)
    {
        using var key = Registry.LocalMachine.OpenSubKey(EnvironmentRegPath, writable: true)
                        ?? throw new UnauthorizedAccessException("无法打开系统环境变量注册表项，请使用管理员权限运行。");

        string current = key.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()
                         ?? string.Empty;

        var (merged, added) = MergePathEntries(current, directories);
        if (added.Count == 0)
        {
            return (false, added);
        }

        key.SetValue("Path", merged, RegistryValueKind.ExpandString);
        BroadcastEnvironmentChange();
        return (true, added);
    }

    /// <summary>
    /// Refreshes the current process PATH with the latest machine + user PATH values.
    /// </summary>
    public static void RefreshCurrentProcessPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        string? machine = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine);
        string? user = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User);
        var (merged, _) = MergePathEntries(machine, (user ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries));
        Environment.SetEnvironmentVariable("Path", merged, EnvironmentVariableTarget.Process);
    }

    [SupportedOSPlatform("windows")]
    public static void BroadcastEnvironmentChange()
    {
        SendMessageTimeout(
            new IntPtr(HwndBroadcast),
            WmSettingChange,
            UIntPtr.Zero,
            "Environment",
            SmtoAbortIfHung,
            5000,
            out _);
    }
}
