using System.Text.Json;
using TELAS.Core.Runtime;
using Xunit;

namespace TELAS.Core.Tests;

public class WebUiProcessManagerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "telas-d5-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ResolveConfiguredPaths_UsesDefaultsWhenNoConfigExists()
    {
        var paths = WebUiProcessManager.ResolveConfiguredPaths(_tempDir);
        Assert.Equal(Path.Combine(_tempDir, "models"), paths.ModelsDir);
        Assert.Equal(Path.Combine(_tempDir, "outputs"), paths.OutputsDir);
        Assert.Equal(Path.Combine(_tempDir, "server", "dist", "src", "index.js"), paths.ServerEntryPath);
    }

    [Fact]
    public void ResolveConfiguredPaths_ReadsOverridesFromConfigJson()
    {
        string dataDir = Path.Combine(_tempDir, "data");
        Directory.CreateDirectory(dataDir);
        string customModels = @"D:\MyModels";
        string customOutputs = @"D:\MyOutputs";
        File.WriteAllText(
            Path.Combine(dataDir, "config.json"),
            JsonSerializer.Serialize(new { modelsDir = customModels, outputsDir = customOutputs }));

        var paths = WebUiProcessManager.ResolveConfiguredPaths(_tempDir);
        Assert.Equal(customModels, paths.ModelsDir);
        Assert.Equal(customOutputs, paths.OutputsDir);
    }
}
