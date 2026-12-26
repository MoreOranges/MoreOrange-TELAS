using TELAS.Core.SystemCheck;
using Xunit;

namespace TELAS.Core.Tests;

public class SystemEvaluatorTests
{
    private static HardwareSnapshot MakeSnapshot(
        string gpuName = "NVIDIA GeForce RTX 5060 Ti",
        bool isNvidia = true,
        int vramMiB = 16384,
        string? driver = "580.10",
        string? cuda = "13.0",
        long ramMiB = 32768,
        long freeDiskGiB = 100,
        bool isWindows64 = true) =>
        new(
            OsDescription: "Microsoft Windows 11 Pro",
            IsWindows64Bit: isWindows64,
            TotalRamMiB: ramMiB,
            Gpus: [new GpuInfo(gpuName, isNvidia, vramMiB, driver, cuda)],
            TargetPath: @"C:\",
            FreeDiskBytes: freeDiskGiB * SystemEvaluator.GiB);

    private static SystemCheckItem Item(SystemCheckResult result, string key) =>
        result.Items.Single(i => i.Key == key);

    [Fact]
    public void IdealRtx5060Ti_PassesCompletely()
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(), new SystemCheckOptions(@"C:\", IncludeModels: true));
        Assert.Equal(SystemVerdict.Pass, result.Verdict);
        Assert.True(result.CanProceed);
        Assert.All(result.Items, i => Assert.Equal(CheckStatus.Pass, i.Status));
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3060")]
    [InlineData("NVIDIA GeForce RTX 4070 Laptop GPU")]
    [InlineData("NVIDIA GeForce RTX 5090")]
    public void Rtx30_40_50_PassGpuCheck(string gpuName)
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(gpuName: gpuName));
        Assert.Equal(CheckStatus.Pass, Item(result, "gpu").Status);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 2080 Ti", true)]
    [InlineData("NVIDIA GeForce GTX 1660 Super", true)]
    [InlineData("AMD Radeon RX 7900 XTX", false)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", false)]
    public void UnsupportedGpu_FailsAndBlocks(string gpuName, bool isNvidia)
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(gpuName: gpuName, isNvidia: isNvidia));
        Assert.Equal(CheckStatus.Fail, Item(result, "gpu").Status);
        Assert.Equal(SystemVerdict.Fail, result.Verdict);
        Assert.False(result.CanProceed);
    }

    [Fact]
    public void Cuda127_Fails()
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(cuda: "12.7"));
        Assert.Equal(CheckStatus.Fail, Item(result, "driver").Status);
        Assert.False(result.CanProceed);
    }

    [Fact]
    public void Cuda128_WarnsWithCannotGenerateMessage_AndAllowsProceed()
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(cuda: "12.8"));
        var driver = Item(result, "driver");
        Assert.Equal(CheckStatus.Warn, driver.Status);
        Assert.Contains("升级驱动前无法生成视频", driver.Message);
        Assert.Equal(SystemVerdict.PassWithWarnings, result.Verdict);
        Assert.True(result.CanProceed);
    }

    [Fact]
    public void LowVramAndLowRam_WarnAndAllowProceed()
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(vramMiB: 6144, ramMiB: 16384));
        Assert.Equal(CheckStatus.Warn, Item(result, "vram").Status);
        Assert.Equal(CheckStatus.Warn, Item(result, "ram").Status);
        Assert.Equal(SystemVerdict.PassWithWarnings, result.Verdict);
        Assert.True(result.CanProceed);
    }

    [Fact]
    public void Laptop8GbVramAnd32GbRam_DoNotFalseWarn()
    {
        var result = SystemEvaluator.Evaluate(MakeSnapshot(vramMiB: 8188, ramMiB: 32300));
        Assert.Equal(CheckStatus.Pass, Item(result, "vram").Status);
        Assert.Equal(CheckStatus.Pass, Item(result, "ram").Status);
    }

    [Fact]
    public void DiskSpace_Checks3GbForBaseAnd33GbForModels()
    {
        var baseOk = SystemEvaluator.Evaluate(MakeSnapshot(freeDiskGiB: 5), new SystemCheckOptions(@"C:\", IncludeModels: false));
        Assert.Equal(CheckStatus.Pass, Item(baseOk, "disk").Status);
        Assert.True(baseOk.CanProceed);

        var baseFail = SystemEvaluator.Evaluate(MakeSnapshot(freeDiskGiB: 2), new SystemCheckOptions(@"C:\", IncludeModels: false));
        Assert.Equal(CheckStatus.Fail, Item(baseFail, "disk").Status);
        Assert.False(baseFail.CanProceed);

        var modelsFail = SystemEvaluator.Evaluate(MakeSnapshot(freeDiskGiB: 20), new SystemCheckOptions(@"C:\", IncludeModels: true));
        Assert.Equal(CheckStatus.Fail, Item(modelsFail, "disk").Status);
        Assert.False(modelsFail.CanProceed);
    }

    [Fact]
    public void SelectsSupportedNvidiaGpuWhenHybridLaptopHasIntegratedGpu()
    {
        var snapshot = new HardwareSnapshot(
            OsDescription: "Windows 11",
            IsWindows64Bit: true,
            TotalRamMiB: 32768,
            Gpus:
            [
                new GpuInfo("Intel(R) UHD Graphics", false, 1024, null, null),
                new GpuInfo("NVIDIA GeForce RTX 4060 Laptop GPU", true, 8188, "581.00", "13.0")
            ],
            TargetPath: @"D:\",
            FreeDiskBytes: 200L * SystemEvaluator.GiB);

        var result = SystemEvaluator.Evaluate(snapshot);
        Assert.Equal(SystemVerdict.Pass, result.Verdict);
        Assert.Contains("RTX 4060", Item(result, "gpu").DetectedValue);
    }

    [Fact]
    public void DiskSpace_PassesWhenAnotherDriveHasEnoughSpace_AndListsAllDrives()
    {
        var snapshot = new HardwareSnapshot(
            OsDescription: "Windows 11",
            IsWindows64Bit: true,
            TotalRamMiB: 32768,
            Gpus: [new GpuInfo("NVIDIA GeForce RTX 4060", true, 8192, "581.00", "13.0")],
            TargetPath: @"C:\",
            FreeDiskBytes: 1L * SystemEvaluator.GiB,
            AllDrives:
            [
                new DriveSpaceInfo(@"C:\", 1L * SystemEvaluator.GiB, 200L * SystemEvaluator.GiB),
                new DriveSpaceInfo(@"D:\", 200L * SystemEvaluator.GiB, 500L * SystemEvaluator.GiB)
            ]);

        var result = SystemEvaluator.Evaluate(snapshot, new SystemCheckOptions(@"C:\", IncludeModels: true));
        var disk = Item(result, "disk");
        Assert.Equal(CheckStatus.Pass, disk.Status);
        Assert.Contains(@"C:\", disk.DetectedValue);
        Assert.Contains(@"D:\", disk.DetectedValue);
        Assert.Contains(@"D:\", disk.Message);
    }
}
