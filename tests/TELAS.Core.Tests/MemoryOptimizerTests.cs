using System.Text.Json;
using TELAS.Core.Install;
using TELAS.Core.Runtime;
using Xunit;

namespace TELAS.Core.Tests;

public class MemoryOptimizerTests
{
    [Theory]
    [InlineData(null, "16gb")]
    [InlineData(0, "16gb")]
    [InlineData(6144, "6gb")]
    [InlineData(8188, "8gb")]
    [InlineData(8192, "8gb")]
    [InlineData(12288, "12gb")]
    [InlineData(16300, "16gb")]
    [InlineData(24576, "16gb")]
    public void RecommendVramBudget_MapsDetectedVramCleanly(int? vramMiB, string expected)
    {
        Assert.Equal(expected, MemoryOptimizer.RecommendVramBudget(vramMiB));
    }

    [Fact]
    public void BuildDefaultConfigJson_SetsRecommendedVramBudget()
    {
        string json = TelasInstaller.BuildDefaultConfigJson(@"C:\TELAS", detectedVramMiB: 8192);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("8gb", doc.RootElement.GetProperty("defaultVramBudget").GetString());
    }

    [Fact]
    public void TrimWorkingSet_ReturnsValidMeasurements()
    {
        var result = MemoryOptimizer.TrimWorkingSet();
        Assert.True(result.BeforeBytes > 0);
        Assert.True(result.AfterBytes > 0);
    }
}
