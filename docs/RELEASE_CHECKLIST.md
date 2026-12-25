# TELAS 发布与验收清单

对照 `D:\Los-TELA-WebUI\DISTRIBUTION.md` 与已确认需求：

## 组包检查
- [ ] `artifacts\release\` 包含 `TELAS-Setup.exe`、`payload.zip`、`USER_GUIDE.md`、`AGENTS.md`
- [ ] `payload.zip` 内**不含** `data/`、`uploads/`、`outputs/`、个人模型、`tela_backup_*`、日志、缓存
- [ ] `payload.zip` 内**包含** `server/`（含 `node_modules` & `dist`）、`web/`（含 `dist`）、`bin/tela/`、`TELAS.exe`、`telas-cli.exe`、`docs/USER_GUIDE.md`、`docs/AGENTS.md`
- [ ] `data/config.json` 由安装程序生成，默认 `modelsDir` 为 `<安装目录>\models`，无硬编码 `E:\ComfyUI-aki-v3`

## 全新 Windows 环境验收（建议 Windows 沙盒 / 虚拟机）
- [ ] 页 1 系统检测：非 NVIDIA / RTX 20 / CUDA < 12.8 建议退出；CUDA 12.8～12.x 提示“升级驱动前无法生成视频”并允许继续；显存 < 8 GB / 内存 < 32 GB 仅提醒
- [ ] 页 2 环境依赖：自动检测 Node 26+ / FFmpeg / Git / VC++ / NVIDIA 驱动；自动下载安装、断流切镜像、90 秒弹窗、写入系统 `PATH`
- [ ] 页 3 安装选项：自定义目录、同目录 `models\` 优先本地导入、进度条完成、退出
- [ ] 启动器 `TELAS.exe`：一键启动打开 `http://127.0.0.1:3001`、控制台实时日志、停止服务、打开模型/产物目录
- [ ] 引擎升级：拉取 `sfumato-ai/tela` 版本列表、切换版本、SHA256 校验、自动备份与一键回滚
- [ ] 智能体接口：`telas-cli.exe status` 返回 JSON，`telas-cli.exe mcp` 正常响应 `initialize` / `tools/list`
- [ ] 卸载：控制面板卸载可正常执行，选“否”时保留 `models` 和 `outputs`
