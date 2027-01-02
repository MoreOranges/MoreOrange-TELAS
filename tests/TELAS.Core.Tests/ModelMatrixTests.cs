using TELAS.Core.Models;
using Xunit;

namespace TELAS.Core.Tests;

public sealed class ModelMatrixTests
{
    [Theory]
    [InlineData(0, VramTier.Low8Gb)]
    [InlineData(8192, VramTier.Low8Gb)]
    [InlineData(12288, VramTier.Mid12To16Gb)]
    [InlineData(16384, VramTier.Mid12To16Gb)]
    [InlineData(24576, VramTier.High24GbPlus)]
    public void GetVramTier_MapsExpectedRanges(int vramMiB, VramTier expected)
    {
        Assert.Equal(expected, ModelMatrix.GetVramTier(vramMiB));
    }

    [Fact]
    public void Evaluate_MarksPresentMissingAndNotRecommendedFor8Gb()
    {
        string temp = Path.Combine(Path.GetTempPath(), "telas_matrix_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            string rel = Path.Combine(temp, @"diffusion_models\relayvsr_x2_lightx2v_int8_convrot.safetensors");
            Directory.CreateDirectory(Path.GetDirectoryName(rel)!);
            File.WriteAllBytes(rel, new byte[128]);

            var evals = ModelMatrix.Evaluate(temp, 8192);

            var relay = evals.Single(e => e.Entry.Id == "relayvsr-x2");
            Assert.Equal(ModelMatrixStatus.Ready, relay.Status);
            Assert.Equal(128, relay.LocalSizeBytes);
            Assert.False(relay.CanDownload);

            var h3 = evals.Single(e => e.Entry.Id == "h3-ref2va-int4");
            Assert.Equal(ModelMatrixStatus.Missing, h3.Status);
            Assert.True(h3.CanDownload);

            var seed7b = evals.Single(e => e.Entry.Id == "seedvr2-7b");
            Assert.Equal(ModelMatrixStatus.NotRecommended, seed7b.Status);
            Assert.False(seed7b.IsRecommended);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void Evaluate_RecommendsSeedVr27bOn24Gb()
    {
        var evals = ModelMatrix.Evaluate(string.Empty, 24576);
        var seed7b = evals.Single(e => e.Entry.Id == "seedvr2-7b");
        Assert.True(seed7b.IsRecommended);
        Assert.Equal(ModelMatrixStatus.Missing, seed7b.Status);
    }
}
