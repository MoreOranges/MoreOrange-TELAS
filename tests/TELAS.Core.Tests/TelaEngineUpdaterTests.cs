using TELAS.Core.Updates;
using Xunit;

namespace TELAS.Core.Tests;

public class TelaEngineUpdaterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "telas-d6-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void SelectVersionWindow_ReturnsCurrentMinusTwoUpToLatest()
    {
        var baseTime = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        var releases = new[]
        {
            new TelaReleaseInfo("v0.5.28", baseTime.AddDays(2), "https://a/28.zip", null, ""),
            new TelaReleaseInfo("v0.5.27", baseTime.AddDays(1), "https://a/27.zip", null, ""),
            new TelaReleaseInfo("v0.5.26", baseTime, "https://a/26.zip", null, ""),
            new TelaReleaseInfo("v0.5.25", baseTime.AddDays(-1), "https://a/25.zip", null, ""),
            new TelaReleaseInfo("v0.5.24", baseTime.AddDays(-2), "https://a/24.zip", null, ""),
            new TelaReleaseInfo("v0.5.23", baseTime.AddDays(-3), "https://a/23.zip", null, "")
        };

        var window = TelaEngineUpdater.SelectVersionWindow(releases, "v0.5.26", previousCount: 2);
        Assert.Equal(["v0.5.28", "v0.5.27", "v0.5.26", "v0.5.25", "v0.5.24"], window.Select(r => r.TagName));
        Assert.Equal("可升级", window[0].Relation);
        Assert.Equal("当前版本", window[2].Relation);
        Assert.True(window[2].IsCurrent);
        Assert.Equal("可降级", window[3].Relation);
    }

    [Fact]
    public void ParseSha256Sums_FindsMatchingEntry()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string sums = $"{hash} *tela-windows-x86_64-cu134.zip\nffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff  other.zip\n";
        Assert.Equal(hash, TelaEngineUpdater.ParseSha256Sums(sums, "tela-windows-x86_64-cu134.zip"));
        Assert.Null(TelaEngineUpdater.ParseSha256Sums(sums, "missing.zip"));
    }

    [Fact]
    public void BackupAndRollback_RestoresPreviousEngineFiles()
    {
        string engineDir = TelaEngineUpdater.GetEngineDir(_tempDir);
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(engineDir, "tela.exe"), "old-binary");
        File.WriteAllText(Path.Combine(engineDir, "tela.version"), "0.5.25\n");

        Assert.True(TelaEngineUpdater.BackupDirectory(engineDir, TelaEngineUpdater.GetBackupDir(_tempDir)));
        Assert.True(TelaEngineUpdater.HasBackup(_tempDir));

        File.WriteAllText(Path.Combine(engineDir, "tela.exe"), "broken-new-binary");
        File.WriteAllText(Path.Combine(engineDir, "tela.version"), "0.5.26\n");

        var rollback = TelaEngineUpdater.RollbackPrevious(_tempDir);
        Assert.True(rollback.Succeeded);
        Assert.True(rollback.RolledBack);
        Assert.Equal("old-binary", File.ReadAllText(Path.Combine(engineDir, "tela.exe")));
        Assert.Equal("v0.5.25", TelaEngineUpdater.ReadInstalledVersion(_tempDir));
    }

    [Fact]
    public void ParseReleasesAtom_ExtractsTagDateAndArchiveUrls()
    {
        const string atomXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <title>tela v0.5.26</title>
                <updated>2026-12-20T16:46:10Z</updated>
                <link rel="alternate" type="text/html" href="https://github.com/sfumato-ai/tela/releases/tag/v0.5.26"/>
              </entry>
            </feed>
            """;

        var list = TelaEngineUpdater.ParseReleasesAtom(atomXml);
        Assert.Single(list);
        Assert.Equal("v0.5.26", list[0].TagName);
        Assert.Equal("https://github.com/sfumato-ai/tela/releases/download/v0.5.26/tela-windows-x86_64-cu134.zip", list[0].ArchiveUrl);
        Assert.Equal("https://github.com/sfumato-ai/tela/releases/download/v0.5.26/SHA256SUMS.txt", list[0].ChecksumsUrl);
    }

    [Theory]
    [InlineData("sfumato tela 0.6.1 (abi v5)", "v0.6.1")]
    [InlineData("0.6.1", "v0.6.1")]
    [InlineData("v0.5.26\n", "v0.5.26")]
    [InlineData("", null)]
    public void ParseVersionOutput_ExtractsCleanSemverTag(string raw, string? expected)
    {
        Assert.Equal(expected, TelaEngineUpdater.ParseVersionOutput(raw));
    }

    [Fact]
    public void GetEngineDir_ReadsConfiguredTelaPathFromConfigJson()
    {
        string dataDir = Path.Combine(_tempDir, "data");
        Directory.CreateDirectory(dataDir);
        string customTelaExe = Path.Combine(_tempDir, "custom_engine", "tela.exe");
        File.WriteAllText(
            Path.Combine(dataDir, "config.json"),
            System.Text.Json.JsonSerializer.Serialize(new { telaPath = customTelaExe }));

        Assert.Equal(Path.GetDirectoryName(customTelaExe), TelaEngineUpdater.GetEngineDir(_tempDir));
    }
}
