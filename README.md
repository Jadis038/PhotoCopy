# 重影 (ChongYing / PhotoCopy)

> **作者**：Галин  
> **软件图标**：Ho Wing Own（Google Nano Banan 3 修改）  
> **开发**：Google Gemini Neon（Antigravity）  
> **开源协议**：MIT License  
> **适用系统**：Windows 10 21H2 / 22H2 及 Windows 11（x64 独立运行包，免装 .NET 运行库）

---

## 项目简介

**《重影》** 是一款专为摄影师与小记者站打造的开源高速自动导卡、回读校验、相机机型分类与安全弹出工作台。  
软件针对低配办公机（如 Intel i5-7500 + 机械硬盘 HDD + 8GB RAM）做了深度性能与内存虚拟化优化，并支持双屏环境自动优先在 **1 号屏全屏启动**。

---

## 核心特性

### 1. 专业开源拷贝校验引擎（rclone, MIT 协议）
- 内置高星开源引擎 [`rclone/rclone`](https://github.com/rclone/rclone)，具备类 TeraCopy / DIT 专业软件的高速拷贝与错误重试能力。
- **默认开启回读哈希校验**（默认 `XXH3` 极速校验，支持切换 `BLAKE3` / `SHA256` / `MD5` / `SHA1`），逐字节回读比对源卡与目标盘，保障 0 坏片。
- **机械硬盘自适应**：自动识别目标盘是否为 HDD，遇到机械硬盘自动切换为低占用顺序写入，防止磁头频繁寻道导致老电脑卡顿。

### 2. 精准识别 SD 卡与 CFB 卡，严格过滤移动硬盘与 U 盘
- 启动时立即检测已插入的存储卡，并持续通过 `WM_DEVICECHANGE` 监听热插拔。
- **专项优化与品牌识别**：
  - **CFexpress Type B (CFB) 卡**：针对 **CHIPFANCER、ZTYLUS、TOPSSD、至誉科技（Exascend）** 以及 ProGrade、Angelbird、Nextorage、Delkin、Sony MRW 等 CFB 卡/读卡器专项优化，即便被 Windows 识别为“本地固定磁盘”也能精准识别。
  - **SD 卡**：针对 **SanDisk、Kingston、Samsung、Lexar** SD 卡及笔记本内置 SD/MMC 卡槽、常见读卡器专项优化。
- **精准区分移动硬盘与普通 U 盘**：
  - 自动排除系统盘、内置硬盘、目标输出盘、NTFS 盘、超过 4TB 的外接存储、常见移动硬盘/移动固态（如 WD My Passport/Elements、Seagate、Samsung PSSD T5/T7/T9、SanDisk Extreme Portable SSD 等）以及普通 U 盘（DataTraveler、Cruzer、Ultra Fit 等无相机目录的 U 盘），并在日志中透明记录过滤原因。

### 3. 自动建当日活动目录 & 一键安全剪切
- 检测到相机卡后自动在桌面（默认桌面，可自定义更改路径）创建当日活动文件夹，格式如 `2026年1月1日活动`。
- 自动筛选卡中**当天拍摄**的照片（支持 JPG/HEIF/DNG/NEF/CR2/CR3/ARW/RAF/ORF/RW2 等主流 RAW）与视频（MP4/MOV/MXF/MTS/INSV/BRAW/R3D 等）。
- 支持**一键删除内存卡原文件（相当于剪切）**及自动剪切选项：**仅删除已通过回读校验且目标文件完整存在的原文件**。

### 4. 双模式工作流（启动即询问，主界面随时切换）
- **单设备活动**：直接将卡中当日照片与视频高速校验拷贝到当日活动文件夹根目录。
- **多设备活动**：
  - 在当日活动文件夹根目录下自动识别每张素材对应的相机型号并建立精简机型子目录（支持主流相机与运动相机/无人机，包括照片 EXIF、Sony `M4ROOT` XML 伴随文件及视频元数据，且支持在设置中自定义机型映射）。
  - 导完当日照片视频并校验通过后**自动安全弹出**存储卡；若提示“设备正在使用”，先关闭正在浏览该盘符的文件资源管理器窗口，再通过 Windows Restart Manager 智能关闭占用该卡的普通用户程序（**绝不关闭重影自身及系统关键进程，不强制弹出**），弹出后可直接插入下一张卡自动继续导入。

### 5. 镜像优先测速自动更新
- 每次启动在后台优先通过国内镜像站（jsDelivr / ghproxy.net / ghfast.top / gh-proxy.com，失败自动回退 GitHub API）检查新版本。
- 发现更高版本后，自动对多个镜像节点进行并发测速，优先从最快节点自动下载安装包并校验 SHA-256，下载完成后一键覆盖升级。

### 6. 双屏优化 & 轻量级界面
- 启动自动优先在 **1 号屏（主显示器）全屏显示**，适配多显示器与不同 DPI 缩放比例。
- 零高耗能模糊特效、列表全虚拟化、低内存日志缓冲，在 **Intel i5-7500 + HDD + 8GB RAM** 环境下依然流畅稳定。

---

## 下载与安装

1. 前往本仓库的 [Releases 页面](https://github.com/Jadis038/PhotoCopy/releases/latest) 下载安装程序（均内置运行库与 rclone 引擎，双击即装）：
   - **推荐下载（带重影 Logo 图标）**：`ChongYing-v1.11-win-x64-Setup.exe`（74 MB，封装标准 MSI，资源管理器直接显示重影图标）
   - **纯 MSI 安装包**：`ChongYing-v1.11-win-x64.msi`（73 MB，用于静默部署及自动更新）
2. 双击 `.msi` 完成安装，安装结束后会自动在桌面放置 **重影** 快捷方式、添加开始菜单入口并尝试自动固定到“开始”。

---

## 从源码构建

### 环境要求
- Windows 10 21H2+ / Windows 11 (x64)
- .NET 8 SDK
- WiX Toolset v5 (`dotnet tool install --global wix --version 5.0.2`)
- 将开源拷贝引擎 `rclone.exe`（从 [rclone Releases](https://github.com/rclone/rclone/releases) 下载 `windows-amd64` 版本）放入 `engine/` 目录

### 构建命令
```powershell
# 运行全部单元测试、自动递增版本号、打包 MSI 并生成 update.json
.\build.ps1

# 重新打包当前版本（不递增版本号）
.\build.ps1 -NoBump
```

---

## 开源协议

本项目采用 **MIT License** 开源，完整条款见 [LICENSE](LICENSE)。  
集成的第三方开源组件许可声明（rclone、MetadataExtractor、.NET 8、WiX Toolset）见 [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md)。

---

## 声明

1. **数据安全声明**：本软件默认开启源盘与目标盘回读哈希校验，并在执行“删除卡内原文件（剪切）”及“自动安全弹出”前执行完整性与占用安全检查。但存储介质存在物理损坏、意外断电、读卡器接触不良等不可抗力风险，**请摄影师在重要商业或新闻拍摄活动中养成双备份习惯**；本软件按 MIT 协议“按原样”提供，作者及开发者不对任何意外数据损失承担连带责任。
2. **安全弹出声明**：当存储卡被第三方程序占用时，本软件仅尝试关闭正在浏览该盘符的资源管理器窗口及占用该卡文件的普通用户程序，绝不会终止系统关键进程或执行强制断电卸载；若因权限或系统服务占用导致无法安全弹出，软件会中止弹出并提示人工处理。
3. **图标与版权声明**：软件图标由 **Ho Wing Own** 提供原图并经 Google Nano Banan 3 视觉优化，仅供本开源项目使用；文中提及的 CHIPFANCER、ZTYLUS、TOPSSD、至誉科技（Exascend）、SanDisk、Kingston、Samsung、Lexar、Nikon、Canon、Sony、DJI 等商标均归各自权利人所有，仅用于硬件兼容识别说明。
4. **开源免费声明**：《重影》完全免费开源，严禁任何个人或组织倒卖本软件或将其打包植入恶意广告与木马程序。
