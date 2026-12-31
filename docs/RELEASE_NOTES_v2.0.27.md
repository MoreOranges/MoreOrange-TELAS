# TELAS v2.0.27 元启版 发布说明

> **发布日期**：2026-12-31（辞旧迎新，开启 2027 新篇章）  
> **适用平台**：Windows x64 · NVIDIA GPU（`tela v0.6.1` 原生 C++20/CUDA 推理引擎，100% 零 ComfyUI 依赖）

---

## ✨ 本次迭代核心改动（相较 v2.0.0）

### 1. TELAS-WebUI 深度易用性重构
- **三大全屏工作区重排（更符合创作动线）**：
  1. **短剧工作室**：创建项目、管理剧本、人设与分镜。
  2. **资产工坊（合并 `H3-Image` 生图 + 角色音色）**：支持自由生图、角色三视图、场景、关键道具生成，并内置**角色音色锚定与人设音色种子抽卡/锁定**。
  3. **导演台**：视频生成（`T2VA` / `FL2VA` / `Ref2VA`）+ 实时监视器 + 底部**多轨剪辑台**。
- **清理冗余与样本文本**：清空全部旧模板示例文本，各生成功能均配备 **`清空画布`** 按钮；顶栏移除与启动器重合的「模型路径」按钮（保留在「设置」弹窗折叠入口中）。
- **默认加速策略**：`spark: on`、`stepCache: liteca`、`defaultVramBudget: 7gb`；检测到 `INT4` 底模时，新挂载 LoRA 自动默认使用 `branch` 旁路模式并提示兼容性。

### 2. 导演台多轨剪辑与字幕工作流优化
- **生成镜头默认无字幕**：确保原始分镜画面干净通透。
- **导演台下方新增 `导出时烧录字幕` 复选框（默认不勾选）**：只有手动勾选后，导出 MP4 才会烧录字幕。
- **新增「从剧本导入台词」**：自动从短剧工作室剧本中提取 `角色名：台词` / `角色名（动作）：台词` 对话行，过滤场景头与镜头建议，支持每条字幕单独勾选与时间轴微调。
- **多格式导出**：支持 `MP4` 视频（`h264_nvenc` 硬编优先 + `libx264` 自动回退）、`WAV` 与 `MP3` 音频导出，支持自定义文件名与入/出点裁切。

### 3. 全量画幅比例与自定义比例
- 生图（资产工坊 `H3-Image`）与生视频（导演台 `T2VA` / `FL2VA` / `Ref2VA`）统一支持 **11 种画幅比例**：
  - 原有：`16:9`、`9:16`、`1:1`、`21:9`
  - 新增：**`16:10`、`10:16`、`3:4`、`4:3`、`2:3`、`3:2`、`自定义比例`（自定义 W/H，自动 32px 网格对齐并持久化保存）**

### 4. TELAS 启动器体验优化
- **合并底部主操作按钮**：
  - 服务未启动 → **`一键启动`**
  - 服务启动中 → **`启动中…`**
  - 服务运行中 → 自动切换为 **`打开 WebUI 网页`**（点击直接打开浏览器，避免禁用疑惑）
- **快捷栏精简均衡**：移除重复的独立「打开 WebUI 网页」按钮，由 **`打开用户手册`** 与 **`打开配置文件`** 均匀平分整行空间。
- 窗口标题与侧栏显示版本号：**`TELAS 启动器 v2.0.27 元启版`**。

### 5. 超分预设与双模型实测调优
- 导演台监视器 `一键超分` 下拉选项清晰标注用途：
  - **`RelayVSR 2x（预览/批量 · 快）`**（默认）
  - `RelayVSR 4x`
  - **`SeedVR2 3B 2x（定稿/特写精修）`**
  - `SeedVR2 7B（大显存）`

#### 实测参考（RTX 3070 Ti Laptop 8GB，`960×544` → `1920×1088`，3 秒 / 73 帧）
| 模型 | 总耗时 | 峰值显存 | 文件大小 | 推荐场景 |
| --- | --- | --- | --- | --- |
| **RelayVSR 2x (INT8)** | **`9.77 s`** | `6.38 GiB` | `7.16 MB` | 日常预览、批量分镜超分（忠实清晰、零分块） |
| **SeedVR2 3B (INT8)** | **`207.84 s`** | `6.27 GiB` | `8.33 MB` | 最终定稿成片、特写关键镜精修（皮肤/火星/毛发纹理更锐利） |

---

## 📦 新增超分模型下载地址与存放路径

> 国内下载可将网址中的 `huggingface.co` 替换为 **`hf-mirror.com`**。

### 1. RelayVSR 2x（强烈推荐 · 必选）
- **官方文件列表**：https://huggingface.co/Comfy-Org/RelayVSR/tree/main
- **国内镜像**：https://hf-mirror.com/Comfy-Org/RelayVSR/tree/main
- **源仓库**：https://huggingface.co/kopper/RelayVSR ｜ https://huggingface.co/lightx2v/RelayVSR_X2
- **文件与存放位置**：
  - `diffusion_models/relayvsr_x2_lightx2v_int8_convrot.safetensors`（`4.81 GB`）→ 放入 **`<安装目录>\models\diffusion_models\`**
  - `vae/relayvsr_flash_vae_x2_fp32.safetensors`（`0.12 GB`）→ 放入 **`<安装目录>\models\vae\`**

### 2. SeedVR2 3B（定稿精修 · 选装，8GB 显卡请下 3B INT8）
- **官方文件列表**：https://huggingface.co/Comfy-Org/SeedVR2/tree/main
- **国内镜像**：https://hf-mirror.com/Comfy-Org/SeedVR2/tree/main
- **字节原始仓库**：https://huggingface.co/ByteDance-Seed/SeedVR2-3B
- **文件与存放位置**：
  - `diffusion_models/seedvr2_3b_int8_convrot.safetensors`（`3.22 GB`）→ 放入 **`<安装目录>\models\diffusion_models\`**
  - `vae/seedvr2_ema_vae_fp16.safetensors`（`0.47 GB`）→ 放入 **`<安装目录>\models\vae\`**

---

## 🗂 基础核心模型（若首次安装请一并确认）
- DiT / Text Encoder / VAE：https://huggingface.co/sfumato-ai
- **H3-Image 与 Pika_H3 Turbo LoRA** 等完整清单见同目录 `USER_GUIDE.md` 与 `RELEASE_NOTES_v2.md`。

---

## ✅ 质量验收（2026-12-31）
- `TELAS-WebUI / server`：`tsc --noEmit` ✅ ｜ `vitest` **12 文件 / 158 项通过**
- `TELAS-WebUI / web`：`tsc --noEmit` ✅ ｜ `vitest` **4 文件 / 102 项通过** ｜ `vite build` ✅
- `TELAS Launcher / Core`：`dotnet build` 0 警告 0 错误 ｜ `dotnet test` **55 项通过**
- 端到端实战验证：赛罗奥特曼大战进击的巨人（纯中文提示词 + 三视图 + 双人防串关键帧 + `FL2VA` 尾帧无缝衔接 + 导演台无字幕合成 + `RelayVSR 2x` / `SeedVR2 3B` 双超分实测）✅
