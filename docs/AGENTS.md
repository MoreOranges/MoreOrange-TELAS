# TELAS 本地智能体维护指南（AGENTS.md）

本文件说明如何通过 **命令行（`telas-cli.exe`）** 或 **MCP（`telas-cli.exe mcp`）** 安全维护本地 TELAS（TELA-WebUI + `sfumato-ai/tela` 推理引擎）。

适用于 **Antigravity、Codex、WorkBuddy** 等本地智能体。

## 安全边界（必须遵守）

- **禁止**删除、移动或改写 `models/` 中的模型权重文件。
- **禁止**删除 `outputs/` 中用户已生成的视频/图片作品。
- 升级 `sfumato-ai/tela` 引擎前会自动备份旧版本至 `bin/tela_backup_prev/`；若升级后生成异常，请立即执行 `rollback`。

## 一、CLI 调用（全部返回 JSON）

```powershell
# 查看当前安装状态、路径、引擎版本与 WebUI 运行状态
.\telas-cli.exe status --dir .

# 检测电脑配置（内存、显卡、显存、驱动/CUDA、磁盘）
.\telas-cli.exe check-system --path . --include-models

# 检测环境依赖（Node 26+、FFmpeg/ffprobe、Git、VC++、NVIDIA 驱动）
.\telas-cli.exe check-deps

# 拉取 sfumato-ai/tela 版本列表（当前版本往前 2 个 ~ 最新版）
.\telas-cli.exe list-updates --dir .

# 下载并安装指定引擎版本（自动校验 SHA256、备份旧版、失败自动回滚）
.\telas-cli.exe update --version v0.5.26 --dir .

# 一键回滚到上一版引擎备份
.\telas-cli.exe rollback --dir .

# 打开模型 / 产物文件夹
.\telas-cli.exe open-models --dir .
.\telas-cli.exe open-outputs --dir .
```

## 二、MCP 接入（stdio JSON-RPC 2.0）

在智能体的 MCP 配置中添加：

```json
{
  "mcpServers": {
    "telas": {
      "command": "C:\\TELAS\\telas-cli.exe",
      "args": ["mcp", "--dir", "C:\\TELAS"]
    }
  }
}
```

可用 MCP 工具：

| 工具名 | 说明 |
|---|---|
| `telas_status` | 返回路径、当前引擎版本、备份状态与 WebUI 健康状态 |
| `telas_check_system` | 硬件与驱动/CUDA 检测 |
| `telas_check_deps` | 运行环境依赖检测 |
| `telas_list_updates` | 查询 `sfumato-ai/tela` 可切换版本列表 |
| `telas_update_engine` | 下载安装指定 `version`（含校验与自动回滚） |
| `telas_rollback_engine` | 回滚到 `bin/tela_backup_prev` |
| `telas_get_paths` | 返回 `modelsDir` / `outputsDir` / `dataDir` |
