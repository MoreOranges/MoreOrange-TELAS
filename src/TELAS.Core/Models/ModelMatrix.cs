namespace TELAS.Core.Models;

public enum VramTier
{
    Low8Gb,
    Mid12To16Gb,
    High24GbPlus
}

public enum ModelMatrixStatus
{
    Ready,
    Missing,
    NotRecommended
}

public sealed record ModelMatrixEntry(
    string Id,
    string DisplayName,
    string FeatureModule,
    string RelativePath,
    long ApproxBytes,
    string? RepoId,
    string? UpstreamPath,
    VramTier[] RecommendedTiers,
    bool RequiredForModule,
    string Notes)
{
    public string FileName => Path.GetFileName(RelativePath);
    public string TargetSubdir => Path.GetDirectoryName(RelativePath) ?? string.Empty;
    public string SizeText => LocalModelAsset.FormatBytes(ApproxBytes);
}

public sealed record ModelMatrixEvaluation(
    ModelMatrixEntry Entry,
    ModelMatrixStatus Status,
    string StatusText,
    string? LocalPath,
    long LocalSizeBytes,
    bool IsRecommended)
{
    public bool CanDownload =>
        !string.IsNullOrWhiteSpace(Entry.RepoId) &&
        !string.IsNullOrWhiteSpace(Entry.UpstreamPath) &&
        Status != ModelMatrixStatus.Ready;

    public string StatusColorHex => Status switch
    {
        ModelMatrixStatus.Ready => "#16A34A",
        ModelMatrixStatus.Missing => "#D97706",
        ModelMatrixStatus.NotRecommended => "#64748B",
        _ => "#64748B"
    };

    public string DisplaySize => LocalSizeBytes > 0
        ? LocalModelAsset.FormatBytes(LocalSizeBytes)
        : Entry.SizeText;
}

public static class ModelMatrix
{
    private const long GiB = 1024L * 1024L * 1024L;

    public static VramTier GetVramTier(int vramMiB)
    {
        if (vramMiB <= 0 || vramMiB <= 10240) return VramTier.Low8Gb;
        if (vramMiB <= 18432) return VramTier.Mid12To16Gb;
        return VramTier.High24GbPlus;
    }

    public static string GetTierLabel(VramTier tier) => tier switch
    {
        VramTier.Low8Gb => "8GB 档（INT4 + RelayVSR 2x）",
        VramTier.Mid12To16Gb => "12–16GB 档（INT4 / NVFP4）",
        VramTier.High24GbPlus => "24GB+ 档（全量 / 7B 超分）",
        _ => "通用档"
    };

    public static readonly IReadOnlyList<ModelMatrixEntry> All =
    [
        // 视频生成（必选）
        new(
            Id: "h3-ref2va-int4",
            DisplayName: "MiniMax H3 Ref2VA INT4 (DiT)",
            FeatureModule: "视频生成",
            RelativePath: @"diffusion_models\minimax_h3\minimax-h3-ref2va-int4.safetensors",
            ApproxBytes: (long)(10.97 * GiB),
            RepoId: "sfumato-ai/MiniMax-H3-INT4",
            UpstreamPath: "dit/minimax-h3-ref2va-int4.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "核心视频底模（T2VA / FL2VA / Ref2VA）"),
        new(
            Id: "qwen3vl-32b-int4",
            DisplayName: "Qwen3-VL 32B INT4 (文本编码器)",
            FeatureModule: "视频生成",
            RelativePath: @"text_encoders\qwen3vl_32b_minimax_h3_int4.safetensors",
            ApproxBytes: (long)(13.71 * GiB),
            RepoId: "sfumato-ai/MiniMax-H3-INT4",
            UpstreamPath: "text_encoders/qwen3vl_32b_minimax_h3_int4.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "中文提示词与多模态理解必装"),
        new(
            Id: "video-vae-int8",
            DisplayName: "MiniMax H3 Video VAE INT8",
            FeatureModule: "视频生成",
            RelativePath: @"vae\minimax\minimax_h3_video_vae_int8_convrot.safetensors",
            ApproxBytes: (long)(2.62 * GiB),
            RepoId: "Comfy-Org/MiniMax-H3",
            UpstreamPath: "vae/minimax_h3_video_vae_int8_convrot.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "推荐默认视频解码 VAE（v0.6.4 已修 sm_86 漂移）"),
        new(
            Id: "audio-vae-fp32",
            DisplayName: "MiniMax H3 Audio VAE FP32",
            FeatureModule: "视频生成",
            RelativePath: @"vae\minimax\minimax_h3_audio_vae_fp32.safetensors",
            ApproxBytes: (long)(0.56 * GiB),
            RepoId: "Comfy-Org/MiniMax-H3",
            UpstreamPath: "vae/minimax_h3_audio_vae_fp32.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "原生同步音画解码必装"),

        // 生图 / 三视图
        new(
            Id: "h3-image-int4",
            DisplayName: "MiniMax H3-Image INT4",
            FeatureModule: "生图/三视图",
            RelativePath: @"diffusion_models\H3-IMAGE\minimax-h3-image-int4.safetensors",
            ApproxBytes: (long)(10.97 * GiB),
            RepoId: "sfumato-ai/MiniMax-H3-INT4",
            UpstreamPath: "dit/minimax-h3-image-int4.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "资产工坊自由生图、角色三视图、场景、关键帧"),
        new(
            Id: "h3-image-vae-fp16",
            DisplayName: "MiniMax H3-Image VAE FP16",
            FeatureModule: "生图/三视图",
            RelativePath: @"vae\H3-IMAGE\minimax_h3_image_vae_fp16.safetensors",
            ApproxBytes: (long)(1.09 * GiB),
            RepoId: "Comfy-Org/MiniMax-H3-Image",
            UpstreamPath: "vae/minimax_h3_image_vae_fp16.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "H3-Image 配套解码器"),

        // Turbo 加速 LoRA
        new(
            Id: "pika-turbo-8step",
            DisplayName: "Pika H3 Flex Turbo 8-step HD",
            FeatureModule: "Turbo 加速",
            RelativePath: @"loras\Pika_H3\pika_h3_flex_turbo_8step_hd_ref2va.safetensors",
            ApproxBytes: (long)(3.64 * GiB),
            RepoId: "Pika-Labs/Pika-H3-Flex-Turbo-LoRA",
            UpstreamPath: "pika_h3_flex_turbo_8step_hd_ref2va.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: false,
            Notes: "推荐默认加速（8 步高质量，INT4 底模自动走 branch）"),
        new(
            Id: "pika-turbo-4step",
            DisplayName: "Pika H3 Flex Turbo 4-step Lite",
            FeatureModule: "Turbo 加速",
            RelativePath: @"loras\Pika_H3\pika_h3_flex_turbo_4step_ref2va_lite_r32.safetensors",
            ApproxBytes: (long)(0.29 * GiB),
            RepoId: "Pika-Labs/Pika-H3-Flex-Turbo-LoRA",
            UpstreamPath: "pika_h3_flex_turbo_4step_ref2va_lite_r32.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: false,
            Notes: "轻量快速预览（4 步 / 296 MB）"),

        // 视频超分
        new(
            Id: "relayvsr-x2",
            DisplayName: "RelayVSR 2x INT8",
            FeatureModule: "视频超分",
            RelativePath: @"diffusion_models\relayvsr_x2_lightx2v_int8_convrot.safetensors",
            ApproxBytes: (long)(4.81 * GiB),
            RepoId: "Comfy-Org/RelayVSR",
            UpstreamPath: "diffusion_models/relayvsr_x2_lightx2v_int8_convrot.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "默认推荐：8GB 下 3s 仅约 10s，零分块"),
        new(
            Id: "relayvsr-x2-vae",
            DisplayName: "RelayVSR Flash VAE 2x FP32",
            FeatureModule: "视频超分",
            RelativePath: @"vae\relayvsr_flash_vae_x2_fp32.safetensors",
            ApproxBytes: (long)(0.12 * GiB),
            RepoId: "Comfy-Org/RelayVSR",
            UpstreamPath: "vae/relayvsr_flash_vae_x2_fp32.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: true,
            Notes: "RelayVSR 2x 配套 VAE"),
        new(
            Id: "seedvr2-3b",
            DisplayName: "SeedVR2 3B INT8",
            FeatureModule: "视频超分",
            RelativePath: @"diffusion_models\seedvr2_3b_int8_convrot.safetensors",
            ApproxBytes: (long)(3.22 * GiB),
            RepoId: "Comfy-Org/SeedVR2",
            UpstreamPath: "diffusion_models/seedvr2_3b_int8_convrot.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: false,
            Notes: "选装：定稿/特写精修（8GB 实测可跑但较慢）"),
        new(
            Id: "seedvr2-vae",
            DisplayName: "SeedVR2 EMA VAE FP16",
            FeatureModule: "视频超分",
            RelativePath: @"vae\seedvr2_ema_vae_fp16.safetensors",
            ApproxBytes: (long)(0.47 * GiB),
            RepoId: "Comfy-Org/SeedVR2",
            UpstreamPath: "vae/seedvr2_ema_vae_fp16.safetensors",
            RecommendedTiers: [VramTier.Low8Gb, VramTier.Mid12To16Gb, VramTier.High24GbPlus],
            RequiredForModule: false,
            Notes: "SeedVR2 配套 VAE"),
        new(
            Id: "seedvr2-7b",
            DisplayName: "SeedVR2 7B (大显存)",
            FeatureModule: "视频超分",
            RelativePath: @"diffusion_models\seedvr2_7b_fp16.safetensors",
            ApproxBytes: (long)(15.4 * GiB),
            RepoId: "Comfy-Org/SeedVR2",
            UpstreamPath: "diffusion_models/seedvr2_7b_fp16.safetensors",
            RecommendedTiers: [VramTier.High24GbPlus],
            RequiredForModule: false,
            Notes: "仅推荐 24GB+ 显存使用"),
    ];

    public static IReadOnlyList<ModelMatrixEvaluation> Evaluate(string modelsDir, int vramMiB)
    {
        var tier = GetVramTier(vramMiB);
        var scanned = ModelHubService.ScanLocalModels(modelsDir);
        var byFileName = scanned
            .GroupBy(a => a.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var results = new List<ModelMatrixEvaluation>(All.Count);
        foreach (var entry in All)
        {
            string expectedPath = string.IsNullOrWhiteSpace(modelsDir)
                ? string.Empty
                : Path.Combine(modelsDir, entry.RelativePath);

            string? localPath = null;
            long localSize = 0;

            if (!string.IsNullOrEmpty(expectedPath) && File.Exists(expectedPath))
            {
                localPath = expectedPath;
                localSize = new FileInfo(expectedPath).Length;
            }
            else if (byFileName.TryGetValue(entry.FileName, out var matched))
            {
                localPath = matched.FullPath;
                localSize = matched.SizeBytes;
            }

            bool recommended = entry.RecommendedTiers.Contains(tier);
            ModelMatrixStatus status;
            string statusText;
            if (localPath is not null)
            {
                status = ModelMatrixStatus.Ready;
                statusText = "已就绪";
            }
            else if (!recommended)
            {
                status = ModelMatrixStatus.NotRecommended;
                statusText = "不推荐当前配置";
            }
            else
            {
                status = ModelMatrixStatus.Missing;
                statusText = entry.RequiredForModule ? "缺少（必装）" : "缺少（选装）";
            }

            results.Add(new ModelMatrixEvaluation(entry, status, statusText, localPath, localSize, recommended));
        }

        return results;
    }
}
