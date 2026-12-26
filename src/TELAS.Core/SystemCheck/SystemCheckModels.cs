using System.Text.Json.Serialization;

namespace TELAS.Core.SystemCheck;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CheckStatus
{
    Pass,
    Warn,
    Fail
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SystemVerdict
{
    Pass,
    PassWithWarnings,
    Fail
}

public sealed record GpuInfo(
    string Name,
    bool IsNvidia,
    int VramMiB,
    string? DriverVersion,
    string? CudaVersion);

public sealed record DriveSpaceInfo(
    string Name,
    long FreeBytes,
    long TotalBytes);

public sealed record HardwareSnapshot(
    string OsDescription,
    bool IsWindows64Bit,
    long TotalRamMiB,
    IReadOnlyList<GpuInfo> Gpus,
    string TargetPath,
    long FreeDiskBytes,
    string? ProbeWarning = null,
    IReadOnlyList<DriveSpaceInfo>? AllDrives = null);

public sealed record SystemCheckItem(
    string Key,
    string Title,
    CheckStatus Status,
    string DetectedValue,
    string Requirement,
    string Message);

public sealed record SystemCheckOptions(
    string TargetPath = @"C:\",
    bool IncludeModels = false);

public sealed record SystemCheckResult(
    SystemVerdict Verdict,
    bool CanProceed,
    string Summary,
    HardwareSnapshot Snapshot,
    IReadOnlyList<SystemCheckItem> Items,
    DateTimeOffset CheckedAtUtc);
