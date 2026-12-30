using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using TELAS.Core.Models;
using TELAS.Core.Network;
using Xunit;

namespace TELAS.Core.Tests;

public sealed class ProxyAndModelHubTests
{
    [Fact]
    public void ProxyConfig_ValidatesAndBuildsUriCorrectly()
    {
        var disabled = ProxyConfig.Default;
        Assert.Null(disabled.BuildProxyUri());
        Assert.True(disabled.Validate().Valid);

        var http = new ProxyConfig(true, "http", "127.0.0.1", 7890);
        Assert.Equal("http://127.0.0.1:7890/", http.BuildProxyUri()?.ToString());
        Assert.True(http.Validate().Valid);

        var socks = new ProxyConfig(true, "SOCKS5", "127.0.0.1", 10808);
        Assert.Equal("socks5://127.0.0.1:10808/", socks.BuildProxyUri()?.ToString());

        var badPort = new ProxyConfig(true, "http", "127.0.0.1", 70000);
        Assert.False(badPort.Validate().Valid);
        Assert.Null(badPort.BuildProxyUri());
    }

    [Fact]
    public void ProxySettings_PersistsAndAppliesToProcessEnvironment()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "telas_proxy_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new ProxyConfig(true, "http", "127.0.0.1", 10809);
            ProxySettings.SaveToDataDir(tempDir, cfg);
            var loaded = ProxySettings.LoadFromDataDir(tempDir);
            Assert.Equal(cfg, loaded);

            var psi = new ProcessStartInfo("node.exe");
            ProxySettings.ApplyToProcessEnvironment(psi, loaded);
            Assert.Equal("http://127.0.0.1:10809", psi.Environment["HTTP_PROXY"]);
            Assert.Equal("http://127.0.0.1:10809", psi.Environment["HTTPS_PROXY"]);

            ProxySettings.ApplyToProcessEnvironment(psi, ProxyConfig.Default);
            Assert.False(psi.Environment.ContainsKey("HTTP_PROXY"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ModelHubService_ScansWhitelistOnlyAndSuggestsSubdirs()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "telas_models_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, @"diffusion_models\H3-IMAGE"));
            Directory.CreateDirectory(Path.Combine(tempDir, @"loras\MiniMaxH3"));
            Directory.CreateDirectory(Path.Combine(tempDir, @"loras\Krea2"));
            Directory.CreateDirectory(Path.Combine(tempDir, @"text_encoders"));

            File.WriteAllBytes(Path.Combine(tempDir, @"diffusion_models\H3-IMAGE\minimax-h3-image-int4.safetensors"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempDir, @"loras\MiniMaxH3\good.safetensors"), [1, 2]);
            File.WriteAllBytes(Path.Combine(tempDir, @"loras\Krea2\should_ignore.safetensors"), [1, 2]);
            File.WriteAllBytes(Path.Combine(tempDir, @"text_encoders\qwen3vl_32b_minimax_h3_int4.safetensors"), [1, 2]);
            File.WriteAllBytes(Path.Combine(tempDir, @"text_encoders\other_encoder.safetensors"), [1, 2]);

            var scanned = ModelHubService.ScanLocalModels(tempDir);
            Assert.Equal(3, scanned.Count);
            Assert.DoesNotContain(scanned, x => x.FileName == "should_ignore.safetensors");
            Assert.DoesNotContain(scanned, x => x.FileName == "other_encoder.safetensors");

            Assert.Equal(@"vae\H3-IMAGE", ModelHubService.SuggestTargetSubdir("vae/minimax_h3_image_vae_fp16.safetensors"));
            Assert.Equal(@"diffusion_models\H3-IMAGE", ModelHubService.SuggestTargetSubdir("dit/minimax-h3-image-int4.safetensors"));
            Assert.Equal(@"text_encoders", ModelHubService.SuggestTargetSubdir("text_encoders/qwen3vl_32b_minimax_h3_int4.safetensors"));
            Assert.Equal(@"loras\Pika_H3", ModelHubService.SuggestTargetSubdir("loras/pika_h3_turbo.safetensors"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ModelHubService_VerifiesSha256MatchAndMismatch()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "telas_sha_test_" + Guid.NewGuid().ToString("N") + ".safetensors");
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("telas-verify-test-bytes");
            await File.WriteAllBytesAsync(tempFile, payload);
            string expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

            var okResult = await ModelHubService.VerifyDownloadedFileAsync(tempFile, expectedHash);
            Assert.True(okResult.Success);
            Assert.True(okResult.HashVerified);

            var badResult = await ModelHubService.VerifyDownloadedFileAsync(tempFile, new string('0', 64));
            Assert.False(badResult.Success);
            Assert.False(badResult.HashVerified);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
