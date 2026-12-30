# TELAS — TELA-WebUI Windows 安装向导与启动器

<p align="center">
  <img src="assets/telas-icon-preview.png" width="128" alt="TELAS Icon" />
</p>

面向初学者与团队培训的 **Windows 封装安装向导（`TELAS-Setup.exe`）与启动器（`TELAS.exe`）**，基于 **TELAS-WebUI** 与 [sfumato-ai/tela](https://github.com/sfumato-ai/tela) 提供开箱即用的一键部署、环境修复、低内存启动、引擎升级回滚和本地智能体维护接口。

## 功能亮点

- **三步浅色安装向导（`TELAS-Setup.exe`）**
  1. **系统检测**：自动检测操作系统、NVIDIA RTX 30/40/50 显卡、驱动/CUDA、显存、内存及**全部本地磁盘**可用空间，自动推荐剩余最大的盘符。
  2. **环境依赖**：检测 `Node.js 26+`、`FFmpeg / ffprobe`、`VC++ 2015-2022 运行库 (x64)`、`NVIDIA 驱动`。缺失项支持一键下载、静默安装并写入系统级 `PATH`；内置网速监控（0 速 30 秒自动切国内镜像，90 秒提供手动下载网址）与 HTTP `Range` 断点续传。
  3. **安装设置**：自动预填剩余空间最大的盘并自动补全 `\TELAS` 子目录；若安装包同目录存在 `models\`，自动识别并优先本地导入。
- **Fluent 启动器（`TELAS.exe`）**
  - 支持 **深色 / 浅色 / 跟随系统** 实时主题切换，自动记忆。
  - **概览面板**：显卡、显存、内存、当前 TELA 引擎版本一览无余，一键启动/停止 WebUI、释放显存、打开模型/产物文件夹、一键复制诊断信息。
  - **低内存模式**：启动成功后自动最小化并调用 `GC` + `EmptyWorkingSet` 释放客户端内存，控制台上限 150 行，尽量把系统资源让给生视频。
  - **TELA 引擎升级与一键回滚**：自动绕开 GitHub API 403 限流（API → Atom Feed → `gh-proxy.com` 国内镜像），展示当前版本往前 2 个至最新版，校验 SHA256，自动备份旧版至 `tela_backup_prev\`，自检失败自动回滚。
- **本地智能体接口（`telas-cli.exe`）**
  - 全套 JSON 命令：`status`、`check-system`、`check-deps`、`list-updates`、`update`、`rollback`、`open-models`、`open-outputs`、`pack-zip`。
  - 零依赖 **MCP stdio JSON-RPC 2.0 服务**（`telas-cli.exe mcp`），可直接接入 Antigravity、Codex、WorkBuddy。详见 [docs/AGENTS.md](docs/AGENTS.md)。

## 运行要求

- Windows 10 / 11（64 位）
- NVIDIA RTX 30 / 40 / 50 系列显卡，驱动支持 CUDA 12.8+（内置引擎推荐 CUDA 13.0+）
- 建议 8 GB+ 显存、32 GB+ 内存
- 仅装本体约 3 GB 磁盘空间，含 MiniMax H3 必装模型约 33 GB

## 从源码构建

环境需要 **.NET 8 SDK (x64)**。

```powershell
# 运行单元测试
dotnet test TELAS.sln

# 发布自包含单文件 exe 并从 TELAS-WebUI 组装干净的 payload.zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "build\build-release.ps1"
```

## 文档

- 新手使用手册：[docs/USER_GUIDE.md](docs/USER_GUIDE.md)
- 发布与验收清单：[docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md)
- 本地智能体维护指南：[docs/AGENTS.md](docs/AGENTS.md)

## 鸣谢

- 推理引擎：[sfumato-ai/tela](https://github.com/sfumato-ai/tela)
- WebUI 工作台：TELAS-WebUI（独立维护分支）
