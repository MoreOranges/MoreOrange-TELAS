using TELAS.Core.Dependencies;
using TELAS.Core.SystemCheck;
using Xunit;

namespace TELAS.Core.Tests;

public class DependencyCheckerTests
{
    private sealed class FakeDependencyProbe : IDependencyProbe
    {
        public Dictionary<string, string?> Versions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool VcRedistInstalled { get; set; } = true;
        public string? VcRedistVersion { get; set; } = "v14.42.34433.00";
        public GpuInfo? Gpu { get; set; } = new("NVIDIA GeForce RTX 4060", true, 8192, "580.10", "13.0");

        public string? GetCommandVersion(string fileName, string arguments = "--version") =>
            Versions.TryGetValue(fileName, out var value) ? value : null;

        public bool IsVcRedistX64Installed(out string? version)
        {
            version = VcRedistVersion;
            return VcRedistInstalled;
        }

        public GpuInfo? GetPrimaryNvidiaGpu() => Gpu;
    }

    private static FakeDependencyProbe AllReadyProbe()
    {
        var p = new FakeDependencyProbe();
        p.Versions["node.exe"] = "v26.1.0";
        p.Versions["ffmpeg.exe"] = "ffmpeg version 7.1-essentials";
        p.Versions["ffprobe.exe"] = "ffprobe version 7.1-essentials";
        p.Versions["git.exe"] = "git version 2.56.1.windows.2";
        return p;
    }

    [Fact]
    public void AllDependenciesInstalled_ReturnsAllReady()
    {
        var result = DependencyChecker.CheckAll(AllReadyProbe());
        Assert.True(result.AllReady);
        Assert.False(result.HasBlockingIssues);
        Assert.All(result.Items, i => Assert.Equal(DependencyStatus.Installed, i.Status));
    }

    [Fact]
    public void OutdatedNodeAndMissingFFmpeg_AreBlocking()
    {
        var probe = AllReadyProbe();
        probe.Versions["node.exe"] = "v22.14.0";
        probe.Versions["ffmpeg.exe"] = null;

        var result = DependencyChecker.CheckAll(probe);
        Assert.False(result.AllReady);
        Assert.True(result.HasBlockingIssues);
        Assert.Equal(DependencyStatus.Outdated, result.Items.Single(i => i.Id == DependencyId.NodeJs).Status);
        Assert.Equal(DependencyStatus.Missing, result.Items.Single(i => i.Id == DependencyId.FFmpeg).Status);
    }

    [Fact]
    public void Cuda128Driver_ReturnsWarningNotBlocking()
    {
        var probe = AllReadyProbe();
        probe.Gpu = new GpuInfo("NVIDIA GeForce RTX 3070 Ti", true, 8192, "572.16", "12.8");

        var result = DependencyChecker.CheckAll(probe);
        Assert.False(result.HasBlockingIssues);
        var driver = result.Items.Single(i => i.Id == DependencyId.NvidiaDriver);
        Assert.Equal(DependencyStatus.Warning, driver.Status);
        Assert.Contains("升级驱动前无法生成视频", driver.Message);
    }

    [Fact]
    public void CheckAll_ReturnsOnlyFourRequiredDeps_WithoutGit()
    {
        var probe = AllReadyProbe();
        probe.Versions["git.exe"] = null;

        var result = DependencyChecker.CheckAll(probe);
        Assert.True(result.AllReady);
        Assert.False(result.HasBlockingIssues);
        Assert.Equal(4, result.Items.Count);
        Assert.DoesNotContain(result.Items, i => i.Id == DependencyId.Git);
    }
}
