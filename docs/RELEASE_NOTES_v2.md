# TELAS v2.0 更新说明（Release Notes）

> **核心亮点**：100% 零 ComfyUI 依赖，原生 `tela.exe v0.6.1` + `MiniMax-H3` 视频/生图双引擎全链路闭环，新增启动器「网络代理」与「模型管理与下载」独立标签页，并实测接入 Pika H3 Flex Turbo 加速 LoRA。

---

## 一、本版更新内容

### 1. TELAS 启动器（Windows 客户端）
- **新增「网络代理设置」独立标签页**
  - 支持开启 / 关闭代理，支持 `HTTP/HTTPS` 与 `SOCKS5` 协议、自定义主机地址与端口（默认 `127.0.0.1:7890`）。
  - 一处配置，同时作用于：**模型搜索下载、引擎升级** 以及拉起的 **`TELA-WebUI` / `tela.exe` 子进程**。
  - 内置 **「测试连通性」** 按钮，一键检测 GitHub / Hugging Face / `hf-mirror.com` 延迟。
- **新增「模型管理与下载」独立标签页**
  - 一键扫描本地白名单模型目录并展示分类与体积（自动忽略不兼容 LoRA 目录）。
  - 模型源分为 **国内源（`hf-mirror.com`）** 与 **国外源（`huggingface.co`）**，支持关键词搜索与快捷搜索（`minimax-h3` / `sfumato-ai` / `pika h3`）。
  - 下载时支持断点续传与实时网速显示，**下载完成后自动计算 SHA-256 与官方 LFS 哈希比对**。
- **显存与体验优化**
  - 显存预算新增并默认推荐 **`7gb`**（8GB 笔记本实测减少 PCIe 流式搬运）。
  - 安装向导自动在所选磁盘后追加 `\TELAS` 子目录；支持安装包同目录 `models\` 自动本地导入（跳过同路径自拷贝）。
  - 修复关闭启动器时残留下载任务、引擎升级未走代理、`16gb` 回退索引偏移等 bug。

### 2. TELAS-WebUI 工作台
- **彻底脱离 ComfyUI**：移除独立 AI 音乐 / 写歌与 ComfyUI 桥接代码，保留纯原生 **角色音色锚定**（`data/voices/` + `--ref <audio.wav>`）。
- **提示词中 / 英文双语切换**：主创作区与资产工坊支持中文 / English 一键切换并自动记忆偏好。
- **角色音色 ↔ RefMod / 三视图关联**：支持上传三视图缩略图、绑定 RefMod、侧边栏音色标签提示及 **「一键挂载画面 + 音色」**。
- **资产工坊（M1）**：纯中文/英文双语 **角色三视图** 与 **特殊道具** 设定图模板（直连原生 `H3-Image`）。
- **导演台（M3）**：纯本地 `ffmpeg` 4 轨合成器（视频 / 配音 / BGM / 字幕），**优先使用 NVIDIA GPU 硬编 `h264_nvenc`（失败自动回退 `libx264`）**，支持烧录中文字幕并保留同步音效。
- **短剧工作室 MVP（M4）**：剧本 / 资产库 / 分集分镜三栏管理，无内置 Agent 侧边栏（外部可通过 `telas-cli.exe` / MCP 对接 Antigravity 或 WorkBuddy）；点击分镜一键带入主创作区与出场角色资产。
- **生图多参考图 & 潜空间二采**：`H3-Image` 支持多张参考图上传；生图与视频共用 **`--latent-upscaler`**（倍率 / 重绘幅度 / 步数）。
- **视频推理提速与防呆**：默认预设开启 **`spark: on` + `stepCache: liteca`**；检测到 **INT4 / W4A4 预量化底模**（含「引擎默认」指向 INT4）时，新挂载 LoRA 自动默认 **`branch` 旁路模式**，并对冲突的 `fold` 提供一键修复按钮。

---

## 二、实测性能参考（RTX 3070 Ti Laptop 8GB）

| 场景 | 规格 | 耗时 | 峰值显存 |
| --- | --- | --- | --- |
| 原生 `H3-Image` 场景图（李白） | `1536×1536` · PDD 6 步 | **15.1 秒** | 6.26 GiB |
| 原生 `H3-Image` 角色三视图（迪迦/贝利亚） | `1920×1088` · PDD 6 步 | **14.5–15.0 秒** | 6.25 GiB |
| `Ref2VA` 分镜视频（基线无 LoRA） | `960×544` · 3.0s · 10 步 · `6gb` | 103.4 秒 | 6.28 GiB |
| `Ref2VA` + **`8step_hd` LoRA**（定稿） | `960×544` · 3.0s · `euler 8 步` · `spark on` · `7gb` | **92.9 秒** | 7.32 GiB |
| `Ref2VA` + **`4step_lite_r32` LoRA**（草稿） | `960×544` · 3.0s · `euler 4 步` · `spark on` · `7gb` | **44.1 秒（快 2.35×）** | 7.36 GiB |

---

## 三、快速使用说明

1. **安装**：将 `TELAS-Setup.exe`、`payload.zip` 与（可选）`models\` 文件夹放在同一目录下，双击 `TELAS-Setup.exe` 按向导完成「系统检测 → 环境依赖 → 安装位置」。
2. **启动与代理**：打开 **TELAS 启动器** → 如需访问 GitHub / Hugging Face，先在 **「网络代理设置」** 开启代理并填入端口（如 `7890`），点「保存代理设置」和「测试连通性」。
3. **补下/校验模型**：在 **「模型管理与下载」** 点击「重新扫描本地」查看已安装模型，或选择国内/国外源直接搜索下载（自动校验 SHA-256）。
4. **一键启动 WebUI**：回到「概览与启动」，8GB 笔记本建议显存预算选 **`7gb`**，点击 **「一键启动」**。
5. **推荐创作流**：
   - 先用 **资产工坊（H3-Image）** 生成角色三视图和场景参考图 → 在左侧制作 **RefMod** 锁形象，在 **「角色音色」** 中关联三视图/RefMod 锁声音。
   - **长镜头防串位秘诀**：双人战斗或复杂剧情请拆成 **2–4 秒独立短镜**，每镜只挂 1 个角色 RefMod + 1 个场景 RefMod。
   - **草稿 → 定稿工作流**：先用 `4step_lite_r32`（`branch` · `euler 4 步` · `shift 6/3` · **44 秒**）快速抽卡；满意后锁定种子切到 `8step_hd`（`branch` · `euler 8 步` · **93 秒**）出高清正片。
   - 最后进 **「导演台」** 拼接各镜头、叠加配音/BGM、烧录中文字幕一键导出 MP4（自动优先 NVIDIA GPU 硬编）。

---

## 四、所有对应模型下载网址（均已通过 SHA-256 校验）

> 全部文件放入 `<安装目录>\models\` 对应子目录即可被启动器与 WebUI 自动识别。

### A. 核心必装（视频 + 文本编码 + 视频/音频 VAE）
| 模型 | 大小 | 存放子目录 | 官方地址（Hugging Face） | 国内镜像（`hf-mirror.com`） | SHA-256 |
| --- | --- | --- | --- | --- | --- |
| `minimax-h3-ref2va-int4.safetensors` | 10.97 GB | `models\diffusion_models\minimax_h3\` | https://huggingface.co/sfumato-ai/MiniMax-H3-INT4/resolve/8d84e5ea06fcb341efb78478c2f5a947452f34d9/dit/minimax-h3-ref2va-int4.safetensors | https://hf-mirror.com/sfumato-ai/MiniMax-H3-INT4/resolve/8d84e5ea06fcb341efb78478c2f5a947452f34d9/dit/minimax-h3-ref2va-int4.safetensors | `f058e417066074ff6d523c7ccfc839a5766b7721a78629d539b4881b71acff17` |
| `qwen3vl_32b_minimax_h3_int4.safetensors` | 13.71 GB | `models\text_encoders\` | https://huggingface.co/sfumato-ai/MiniMax-H3-INT4/resolve/main/text_encoders/qwen3vl_32b_minimax_h3_int4.safetensors | https://hf-mirror.com/sfumato-ai/MiniMax-H3-INT4/resolve/main/text_encoders/qwen3vl_32b_minimax_h3_int4.safetensors | `55aa13b2a012ca32f09f1c898e93f66344f3b897559068d11733dabff6ac0a6b` |
| `minimax_h3_video_vae_int8_convrot.safetensors` | 2.62 GB | `models\vae\minimax\` | https://huggingface.co/Comfy-Org/MiniMax-H3/resolve/main/vae/minimax_h3_video_vae_int8_convrot.safetensors | https://hf-mirror.com/Comfy-Org/MiniMax-H3/resolve/main/vae/minimax_h3_video_vae_int8_convrot.safetensors | `52a2c8c73583c86e4f41cdcce3a6ad0ea562987bc0bf3d60a0cef5f5c8e60c0e` |
| `minimax_h3_audio_vae_fp32.safetensors` | 577.2 MB | `models\vae\minimax\` | https://huggingface.co/Comfy-Org/MiniMax-H3/resolve/main/vae/minimax_h3_audio_vae_fp32.safetensors | https://hf-mirror.com/Comfy-Org/MiniMax-H3/resolve/main/vae/minimax_h3_audio_vae_fp32.safetensors | `8e505d95dd1561d47abd43d4238fd40d9bb1ae9e147ed0a4cba778d76ae4db48` |

### B. 原生高清生图（`H3-Image`，用于角色三视图 / 道具 / 场景图）
| 模型 | 大小 | 存放子目录 | 官方地址（Hugging Face） | 国内镜像（`hf-mirror.com`） | SHA-256 |
| --- | --- | --- | --- | --- | --- |
| `minimax-h3-image-int4.safetensors` | 10.97 GB | `models\diffusion_models\H3-IMAGE\` | https://huggingface.co/sfumato-ai/MiniMax-H3-INT4/resolve/main/dit/minimax-h3-image-int4.safetensors | https://hf-mirror.com/sfumato-ai/MiniMax-H3-INT4/resolve/main/dit/minimax-h3-image-int4.safetensors | `6ae05bbf938790fca7642f462135ad0043117403d600f1abb6f8611dbc88415c` |
| `minimax_h3_image_vae_fp16.safetensors` | 1.09 GB | `models\vae\H3-IMAGE\` | https://huggingface.co/Comfy-Org/MiniMax-H3-Image/resolve/main/vae/minimax_h3_image_vae_fp16.safetensors | https://hf-mirror.com/Comfy-Org/MiniMax-H3-Image/resolve/main/vae/minimax_h3_image_vae_fp16.safetensors | `d80e9c2e5cfc9844869961ff5a58c9a9e52182df6bfb30b26018dd7f348721af` |

### C. Turbo 加速 LoRA（强烈推荐，INT4 底模请使用 `branch` 模式）
| 模型 | 大小 | 存放子目录 | 官方地址（Hugging Face） | 国内镜像（`hf-mirror.com`） | SHA-256 |
| --- | --- | --- | --- | --- | --- |
| `pika_h3_flex_turbo_4step_ref2va_lite_r32.safetensors`（4 步草稿） | 295.8 MB | `models\loras\Pika_H3\` | https://huggingface.co/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/resolve/main/pika_h3_flex_turbo_4step_ref2va_lite_r32.safetensors | https://hf-mirror.com/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/resolve/main/pika_h3_flex_turbo_4step_ref2va_lite_r32.safetensors | `c9482ccfffd2580b57a0b994035a94379afa97bc97dc0b05b5753e8ab906b9bd` |
| `pika_h3_flex_turbo_8step_hd_ref2va.safetensors`（8 步高清定稿） | 3.64 GB | `models\loras\Pika_H3\` | https://huggingface.co/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/resolve/main/pika_h3_flex_turbo_8step_hd_ref2va.safetensors | https://hf-mirror.com/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/resolve/main/pika_h3_flex_turbo_8step_hd_ref2va.safetensors | `dfe46d972408d1094053ff1f30c720bf16176ec334962009767ab0fff29e6de2` |
| `pika_h3_flex_turbo_2step_draft_ref2va.safetensors`（可选 2 步极速） | 3.64 GB | `models\loras\Pika_H3\` | https://huggingface.co/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/resolve/main/pika_h3_flex_turbo_2step_draft_ref2va.safetensors | https://hf-mirror.com/Pika-Labs/Pika-H3-Flex-Turbo-LoRA/resolve/main/pika_h3_flex_turbo_2step_draft_ref2va.safetensors | `2b492374a8407afa95f3cdff92e8b8ccd1fff7139ac13ffd6a987d33cd81e341` |

### D. 可选扩展 VAE
| 模型 | 大小 | 存放子目录 | 官方地址（Hugging Face） | 国内镜像（`hf-mirror.com`） | SHA-256 |
| --- | --- | --- | --- | --- | --- |
| `minimax_h3_video_vae_fp16.safetensors` | 4.85 GB | `models\vae\` | https://huggingface.co/Comfy-Org/MiniMax-H3/resolve/main/vae/minimax_h3_video_vae_fp16.safetensors | https://hf-mirror.com/Comfy-Org/MiniMax-H3/resolve/main/vae/minimax_h3_video_vae_fp16.safetensors | `7c1f131492e7eddacaac9069a61b81bdd39de5cc96561e677c5eab1cdce5e522` |
