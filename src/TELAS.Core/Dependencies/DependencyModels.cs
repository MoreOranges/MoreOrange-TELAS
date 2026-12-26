using System.Text.Json.Serialization;

namespace TELAS.Core.Dependencies;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DependencyId
{
    NodeJs,
    FFmpeg,
    Git,
    VcRedist,
    NvidiaDriver
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DependencyStatus
{
    Installed,
    Missing,
    Outdated,
    Warning
}

public sealed record DownloadSource(
    string Label,
    string Url,
    bool IsMirror);

public sealed record DependencyDefinition(
    DependencyId Id,
    string DisplayName,
    string Requirement,
    bool AutoInstallable,
    IReadOnlyList<DownloadSource> Sources,
    string ManualPageUrl,
    bool IsRequired = true);

public sealed record DependencyCheckItem(
    DependencyId Id,
    string DisplayName,
    DependencyStatus Status,
    string? DetectedVersion,
    string Requirement,
    bool AutoInstallable,
    string Message,
    string ManualPageUrl,
    IReadOnlyList<DownloadSource> Sources,
    bool IsRequired = true);

public sealed record DependencyCheckResult(
    bool AllReady,
    bool HasBlockingIssues,
    string Summary,
    IReadOnlyList<DependencyCheckItem> Items,
    DateTimeOffset CheckedAtUtc);
