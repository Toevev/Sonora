# Sonora • 朗声

面向 Windows 10/11 教室触控大屏的轻量级早读音量监测与提醒桌面工具。

![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D4?style=flat-square)
![Framework](https://img.shields.io/badge/Framework-.NET%208%20WPF-512BD4?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-2EA043?style=flat-square)

<!-- ![Sonora Preview](docs/assets/preview.png) -->

## 运行环境

- **操作系统**：Windows 10 / Windows 11（x64，推荐开启桌面应用麦克风权限：`设置 › 隐私和安全性 › 麦克风`）
- **运行方式**：[Releases](https://github.com/Toevev/Sonora/releases) 提供的独立单文件免安装，无需预装 .NET 运行时
- **源码编译**：需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows Desktop）

## 核心功能

### 实时音量监测
- **WASAPI 低开销采集**：基于 NAudio 采集麦克风音频流并计算 RMS / dBFS，结合校准偏移量与 EMA 平滑输出实时分贝读数。
- **持续判定与迟滞防误报**：仅当音量连续低于阈值达到设定时长才触发低音量提醒，避免句间换气与短暂停顿误报；回升至迟滞区间以上持续确认后自动解除。
- **三态视觉反馈与触控优化**：提供空闲、正常、预警、低音量警示四段状态反馈，适配大屏触控热区，支持独立悬浮迷你条（`WS_EX_NOACTIVATE` 不抢占课件焦点）。

### 定时调度与托盘驻留
- **早读定时计划**：内置工作日与周末规则配置，支持按星期与起止时间段自动开启/停止监测，并可联动自动切入迷你条或结束隐藏至托盘。
- **单实例与系统托盘**：互斥锁防多开并支持跨进程唤醒，托盘右键菜单支持快速切换主窗口、迷你条与启停监测；支持 `--silent` / `--minimized` 静默启动。
- **防息屏保护**：监测运行期间自动阻止系统休眠与显示器熄屏，暂停或退出时立即释放。

### 每日早读简报
- **有效会话统计**：自动剔除静音或无信号采样时段，有效监测满 60 秒后生成本次早读统计弹窗并写入历史记录。
- **离线 HTML 日报**：按日期自动汇总并导出自包含的离线 HTML 早读简报至程序目录下的 `Reports/` 文件夹。
- **便携本地存储**：配置文件（`config.json`）、历史记录（`history.json`）与简报均基于 `AppContext.BaseDirectory` 读写，兼容单文件发布。

## 下载与源码编译

### 直接使用
1. 前往 [Releases](https://github.com/Toevev/Sonora/releases) 下载最新发布的 `Sonora.exe`。
2. 放置于任意可写目录后双击运行，配置与简报数据将保存在程序同级目录。

### 从源码编译

```powershell
git clone https://github.com/Toevev/Sonora.git
cd Sonora
dotnet restore
dotnet build -c Release
```

运行无界面自检（验证程序集元信息、配置迁移、检测算法、音频枚举与 XAML 加载）：

```powershell
.\bin\Release\net8.0-windows\Sonora.exe --selftest
```

发布为独立单文件：

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

## 开源致谢

- [WPF-UI](https://github.com/lepoco/wpfui) — Windows Fluent Design WPF 控件与主题库
- [NAudio](https://github.com/naudio/NAudio) — .NET 音频采集与 WASAPI 封装

## License

本项目基于 [MIT License](LICENSE) 开源。
