using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TELAS.Core.Install;
using TELAS.Core.Models;
using Xunit;

namespace TELAS.Core.Tests;

public class ModelCatalogAndInstallTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "telas-d4-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Catalog_Has4RequiredAnd3Optional_WithHfThenMirrorOrder()
    {
        Assert.Equal(4, ModelCatalog.Required.Count);
        Assert.Equal(3, ModelCatalog.Optional.Count);

        foreach (var model in ModelCatalog.All)
        {
            Assert.True(model.Sources.Count >= 2);
            Assert.Contains("huggingface.co", model.Sources[0].Url);
            Assert.False(model.Sources[0].IsMirror);
            Assert.Contains("hf-mirror.com", model.Sources[1].Url);
            Assert.True(model.Sources[1].IsMirror);
        }
    }

    [Fact]
    public void BuildDefaultConfigJson_PointsModelsDirToInstallDir_NotComfyUi()
    {
        string installDir = Path.Combine(_tempDir, "TELAS");
        string json = TelasInstaller.BuildDefaultConfigJson(installDir);
        using var doc = JsonDocument.Parse(json);

        string modelsDir = doc.RootElement.GetProperty("modelsDir").GetString()!;
        Assert.Equal(Path.Combine(Path.GetFullPath(installDir), "models"), modelsDir);
        Assert.DoesNotContain("ComfyUI", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InstallAsync_ExtractsPayload_WritesConfig_AndPrioritizesLocalModelImport()
    {
        string setupSrc = Path.Combine(_tempDir, "setup");
        string installDir = Path.Combine(_tempDir, "installed");
        Directory.CreateDirectory(setupSrc);

        // Create minimal payload.zip
        string payloadZip = Path.Combine(setupSrc, "payload.zip");
        using (var zip = ZipFile.Open(payloadZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("README.md");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("# TELAS test payload");
        }

        // Place one optional model beside setup exe to verify local import priority
        var optionalModel = ModelCatalog.Optional[0];
        string localModelPath = Path.Combine(setupSrc, "models", optionalModel.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(localModelPath)!);
        var modelBytes = Encoding.UTF8.GetBytes("fake-safetensors-bytes");
        await File.WriteAllBytesAsync(localModelPath, modelBytes);

        var installer = new TelasInstaller();
        var outcome = await installer.InstallAsync(new InstallRequest(
            SetupSourceDir: setupSrc,
            InstallDir: installDir,
            InstallClientAndWebUi: true,
            InstallRequiredModels: false,
            OptionalModels: [optionalModel]));

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.HasManualModelsPending);
        Assert.Single(outcome.ImportedModels);
        Assert.Empty(outcome.DownloadedModels);
        Assert.True(File.Exists(Path.Combine(installDir, "README.md")));
        Assert.True(File.Exists(Path.Combine(installDir, "data", "config.json")));
        Assert.Equal(modelBytes, await File.ReadAllBytesAsync(Path.Combine(installDir, "models", optionalModel.RelativePath)));
    }

    [Fact]
    public async Task InstallAsync_SkipsCopyWhenSourceAndDestModelAreSamePath()
    {
        var optionalModel = ModelCatalog.Optional[0];
        string modelPath = Path.Combine(_tempDir, "models", optionalModel.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(modelPath)!);
        var modelBytes = Encoding.UTF8.GetBytes("same-path-model-data");
        await File.WriteAllBytesAsync(modelPath, modelBytes);

        var installer = new TelasInstaller();
        var outcome = await installer.InstallAsync(new InstallRequest(
            SetupSourceDir: _tempDir,
            InstallDir: _tempDir,
            InstallClientAndWebUi: false,
            InstallRequiredModels: false,
            OptionalModels: [optionalModel]));

        Assert.True(outcome.Succeeded);
        Assert.Single(outcome.ImportedModels);
        Assert.Equal(modelBytes, await File.ReadAllBytesAsync(modelPath));
    }
}
