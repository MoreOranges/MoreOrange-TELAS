namespace TELAS.Core.Dependencies;

/// <summary>
/// Authoritative dependency catalog matching user-confirmed sources (2026-12-25).
/// Dynamic latest-version URLs for Node.js and Git are resolved at download time via their APIs;
/// fallback direct links point to the official download pages.
/// </summary>
public static class DependencyCatalog
{
    public const int RequiredNodeMajor = 26;

    public static readonly IReadOnlyList<DependencyDefinition> All =
    [
        new(
            Id: DependencyId.NodeJs,
            DisplayName: "Node.js",
            Requirement: "26.x 及以上",
            AutoInstallable: true,
            Sources:
            [
                new("官方源 (nodejs.org)", "https://nodejs.org/dist/index.json", IsMirror: false),
                new("国内镜像 (npmmirror)", "https://npmmirror.com/mirrors/node/index.json", IsMirror: true)
            ],
            ManualPageUrl: "https://nodejs.org/zh-cn/download"),

        new(
            Id: DependencyId.FFmpeg,
            DisplayName: "FFmpeg / ffprobe",
            Requirement: "可用且加入系统 PATH",
            AutoInstallable: true,
            Sources:
            [
                new("官方源 (gyan.dev)", "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", IsMirror: false),
                new("国内代理 (BtbN / gh-proxy.com)", "https://gh-proxy.com/https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip", IsMirror: true)
            ],
            ManualPageUrl: "https://www.gyan.dev/ffmpeg/builds/"),

        new(
            Id: DependencyId.Git,
            DisplayName: "Git for Windows",
            Requirement: "可选（仅开发者拉取源码需要）",
            AutoInstallable: true,
            Sources:
            [
                new("官方源 (GitHub)", "https://api.github.com/repos/git-for-windows/git/releases/latest", IsMirror: false),
                new("国内镜像 (npmmirror)", "https://registry.npmmirror.com/-/binary/git-for-windows/", IsMirror: true)
            ],
            ManualPageUrl: "https://git-scm.com/download/win",
            IsRequired: false),

        new(
            Id: DependencyId.VcRedist,
            DisplayName: "VC++ 2015-2022 运行库 (x64)",
            Requirement: "Microsoft Visual C++ Redistributable x64",
            AutoInstallable: true,
            Sources:
            [
                new("微软官方 (aka.ms)", "https://aka.ms/vs/17/release/vc_redist.x64.exe", IsMirror: false)
            ],
            ManualPageUrl: "https://learn.microsoft.com/zh-cn/cpp/windows/latest-supported-vc-redist"),

        new(
            Id: DependencyId.NvidiaDriver,
            DisplayName: "NVIDIA 显卡驱动",
            Requirement: "支持 CUDA 12.8+（内置引擎推荐 13.0+）",
            AutoInstallable: false,
            Sources: [],
            ManualPageUrl: "https://www.nvidia.cn/drivers/")
    ];

    public static DependencyDefinition Get(DependencyId id) =>
        All.Single(d => d.Id == id);
}
