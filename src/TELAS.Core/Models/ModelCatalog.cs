using TELAS.Core.Dependencies;

namespace TELAS.Core.Models;

public sealed record ModelAsset(
    string Id,
    string DisplayName,
    string Category,
    string RelativePath,
    long ApproxBytes,
    bool IsRequired,
    IReadOnlyList<DownloadSource> Sources,
    string ManualPageUrl);

/// <summary>
/// MiniMax H3 model catalog matching user-confirmed list (2026-12-25):
/// - 4 required files (~29 GB)
/// - 3 optional files from models\vae\ root
/// Download order: Hugging Face official -> hf-mirror.com -> manual download link.
/// </summary>
public static class ModelCatalog
{
    private const long GiB = 1024L * 1024L * 1024L;

    private static IReadOnlyList<DownloadSource> HfSources(string repo, string upstreamSubdir, string fileName)
    {
        string official = $"https://huggingface.co/{repo}/resolve/main/{upstreamSubdir}/{fileName}";
        string mirror = official.Replace("https://huggingface.co/", "https://hf-mirror.com/", StringComparison.OrdinalIgnoreCase);
        return
        [
            new DownloadSource("Hugging Face 官方", official, IsMirror: false),
            new DownloadSource("国内镜像 (hf-mirror.com)", mirror, IsMirror: true)
        ];
    }

    public static readonly IReadOnlyList<ModelAsset> All =
    [
        // --- 4 Required ---
        new(
            Id: "ref2va-int4",
            DisplayName: "MiniMax H3 Ref2VA INT4 (DiT)",
            Category: "必装",
            RelativePath: @"diffusion_models\minimax_h3\minimax-h3-ref2va-int4.safetensors",
            ApproxBytes: (long)(10.97 * GiB),
            IsRequired: true,
            Sources: HfSources("sfumato-ai/MiniMax-H3-INT4", "dit", "minimax-h3-ref2va-int4.safetensors"),
            ManualPageUrl: "https://huggingface.co/sfumato-ai/MiniMax-H3-INT4/tree/main/dit"),

        new(
            Id: "qwen3vl-int4",
            DisplayName: "Qwen3-VL 32B INT4 (文本编码器)",
            Category: "必装",
            RelativePath: @"text_encoders\qwen3vl_32b_minimax_h3_int4.safetensors",
            ApproxBytes: (long)(14.73 * GiB),
            IsRequired: true,
            Sources: HfSources("sfumato-ai/MiniMax-H3-INT4", "text_encoders", "qwen3vl_32b_minimax_h3_int4.safetensors"),
            ManualPageUrl: "https://huggingface.co/sfumato-ai/MiniMax-H3-INT4/tree/main/text_encoders"),

        new(
            Id: "video-vae-int8",
            DisplayName: "MiniMax H3 Video VAE INT8",
            Category: "必装",
            RelativePath: @"vae\minimax\minimax_h3_video_vae_int8_convrot.safetensors",
            ApproxBytes: (long)(2.62 * GiB),
            IsRequired: true,
            Sources: HfSources("Comfy-Org/MiniMax-H3", "vae", "minimax_h3_video_vae_int8_convrot.safetensors"),
            ManualPageUrl: "https://huggingface.co/Comfy-Org/MiniMax-H3/tree/main/vae"),

        new(
            Id: "audio-vae-fp32",
            DisplayName: "MiniMax H3 Audio VAE FP32",
            Category: "必装",
            RelativePath: @"vae\minimax\minimax_h3_audio_vae_fp32.safetensors",
            ApproxBytes: (long)(0.56 * GiB),
            IsRequired: true,
            Sources: HfSources("Comfy-Org/MiniMax-H3", "vae", "minimax_h3_audio_vae_fp32.safetensors"),
            ManualPageUrl: "https://huggingface.co/Comfy-Org/MiniMax-H3/tree/main/vae"),

        // --- 3 Optional (from models\vae\ root) ---
        new(
            Id: "opt-video-vae-fp16",
            DisplayName: "Video VAE FP16 (vae 根目录)",
            Category: "选装",
            RelativePath: @"vae\minimax_h3_video_vae_fp16.safetensors",
            ApproxBytes: (long)(2.62 * GiB),
            IsRequired: false,
            Sources: HfSources("Comfy-Org/MiniMax-H3", "vae", "minimax_h3_video_vae_fp16.safetensors"),
            ManualPageUrl: "https://huggingface.co/Comfy-Org/MiniMax-H3/tree/main/vae"),

        new(
            Id: "opt-video-vae-int8-root",
            DisplayName: "Video VAE INT8 副本 (vae 根目录)",
            Category: "选装",
            RelativePath: @"vae\minimax_h3_video_vae_int8_convrot.safetensors",
            ApproxBytes: (long)(2.62 * GiB),
            IsRequired: false,
            Sources: HfSources("Comfy-Org/MiniMax-H3", "vae", "minimax_h3_video_vae_int8_convrot.safetensors"),
            ManualPageUrl: "https://huggingface.co/Comfy-Org/MiniMax-H3/tree/main/vae"),

        new(
            Id: "opt-audio-vae-fp32-root",
            DisplayName: "Audio VAE FP32 副本 (vae 根目录)",
            Category: "选装",
            RelativePath: @"vae\minimax_h3_audio_vae_fp32.safetensors",
            ApproxBytes: (long)(0.56 * GiB),
            IsRequired: false,
            Sources: HfSources("Comfy-Org/MiniMax-H3", "vae", "minimax_h3_audio_vae_fp32.safetensors"),
            ManualPageUrl: "https://huggingface.co/Comfy-Org/MiniMax-H3/tree/main/vae")
    ];

    public static IReadOnlyList<ModelAsset> Required => All.Where(m => m.IsRequired).ToList();
    public static IReadOnlyList<ModelAsset> Optional => All.Where(m => !m.IsRequired).ToList();

    public static int CountLocalMatches(string setupDir, IEnumerable<ModelAsset> assets)
    {
        string localModelsRoot = Path.Combine(setupDir, "models");
        if (!Directory.Exists(localModelsRoot)) return 0;
        return assets.Count(a => File.Exists(Path.Combine(localModelsRoot, a.RelativePath)));
    }
}
