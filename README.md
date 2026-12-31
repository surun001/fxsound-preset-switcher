# FxSound 设备预设联动 (fxsound-preset-switcher)

为 **FxSound 电竞定制版（1.2.x）** 提供「按输出设备固定绑定预设」功能的轻量级 Windows 伴生托盘工具。零侵入原程序，不修改/注入原 EXE，编译后为单文件绿色 `.exe`。

## 功能特性

- **固定绑定模式**：在界面中为每个播放设备（耳机、扬声器等）手动指定固定预设；临时在 FxSound 中切换预设不会覆盖绑定；未绑定设备保持当前预设不变。
- **静默直达切换（无可见轮询）**：通过 `FxSoundLLHotkeys` 隐藏窗口批量连发（`PostMessageW`）并预测 FxSound 1.2.9 预设顺序选择最短方向，单次重绘直接落到目标预设，正常情况下看不到中间预设滚动；若增删出厂预设导致落偏会自动反向纠偏。
- **实时 UI 状态读取**：通过 Windows UI Automation 直读 FxSound 主窗口控件，即使最小化也能获取最新预设与输出设备状态，避免 `FxSoundLL.settings` 延迟落盘引起的误切。
- **自动校准**：启动本工具、检测到 FxSound 新启动、音效从关闭切到开启（存在待同步任务）或手动点击「保存并立即应用」/托盘「立即同步当前设备预设」时自动校准当前设备预设。
- **高 DPI 深色托盘界面**：自适应高分屏缩放，支持关闭到托盘、单实例唤醒、暂停监听、以及可选的当前用户开机自启（默认关闭）。
- **零外部依赖**：仅使用 Windows 自带的 `.NET Framework 4.x` 编译器 `csc.exe` 构建。

## 环境前提

- Windows 10 / 11 x64
- 系统自带 `.NET Framework 4.x`（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）
- 无需安装 Visual Studio 或其他第三方运行时
- 适配 FxSound 电竞定制版 1.2.x（不随本仓库分发 FxSound 本体或驱动）

## 从 Releases 直接下载（推荐）

普通用户无需安装任何编译环境，直接下载单文件免安装版本即可使用：

1. 打开 [Releases 页面](https://github.com/surun001/fxsound-preset-switcher/releases)，在最新版本中下载：
   - `FxSound-Preset-Switcher-win-x64.exe`（单文件免安装主程序，约 75 KB）
   - `SHA256SUMS.txt`（可选，用于校验文件完整性）
2. 将下载的 `.exe` 放入你的 `FxSound 电竞定制版` 文件夹中（与 `FxSound 电竞定制版.exe` 同级；不放同级也可在 FxSound 运行时自动定位目录）。
3. 双击运行，在界面中为各输出设备选择对应预设后点击 **「保存并立即应用」**。

### 安全提示、杀毒误报与 SHA256 校验

- **关于“未知发布者”或杀毒误报**：本工具为个人开源小工具，未购买商业代码签名证书。下载或首次运行时，Edge/Chrome 浏览器、Windows SmartScreen 或 Defender 可能会提示“未知发布者”或“Windows 已保护你的电脑”。
- **透明构建**：所有官方 Releases 中的 `.exe` 均由本仓库公开的 [`.github/workflows/release.yml`](./.github/workflows/release.yml) 在 GitHub Actions（`windows-latest`）上从源码自动编译发布，无任何第三方闭源打包或捆绑程序。如仍不放心，可按下方步骤在本地自行编译。
- **SHA256 校验方法**：下载后可运行以下命令，将输出的哈希值与同版本 Release 附带的 `SHA256SUMS.txt` 逐字符比对一致后再运行：

  **PowerShell**：
  ```powershell
  Get-FileHash .\FxSound-Preset-Switcher-win-x64.exe -Algorithm SHA256
  ```

  **CMD**：
  ```cmd
  certutil -hashfile FxSound-Preset-Switcher-win-x64.exe SHA256
  ```

## 从源码构建与运行

1. 克隆仓库并进入目录，执行一键构建脚本：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

   脚本会自动生成多分辨率图标 `app.ico` 并嵌入到上级目录的 `FxSound 设备预设联动.exe` 中。

2. 将生成的 `FxSound 设备预设联动.exe` 放到 FxSound 绿色版文件夹中（与 `FxSound 电竞定制版.exe` 同级；不放同级也可在 FxSound 运行时自动定位目录）。

3. 双击运行 `FxSound 设备预设联动.exe`：
   - 分别为各输出设备选择要绑定的预设，点击 **「保存并立即应用」**。
   - 关闭窗口会隐藏到系统托盘；支持传入 `--minimized` 参数直接静默启动到托盘。
   - 本工具不会自动启动或关闭 FxSound。

## 配置说明

- **绑定配置**：优先保存在 FxSound 目录的 `Data\DevicePresetBindings.json`（便于迁移/升级绿色版时随 `Data` 保留），否则保存在程序同目录。文件为可读 UTF-8 JSON。
- **开机自启**（可选，默认关闭）：仅在勾选时写入当前用户注册表项 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\FxSoundDevicePresetSwitcher`（值为 `"<exePath>" --minimized`），取消勾选即删除。

## 目录结构

| 文件 | 说明 |
| --- | --- |
| `Program.cs` | 程序入口、单实例互斥、DPI 感知、`--minimized` 支持 |
| `MainForm.cs` | 高 DPI 自适应深色配置界面与系统托盘菜单 |
| `PresetMonitorService.cs` | 后台监听、防抖、启动校准与重试管理 |
| `FxSoundInterop.cs` | UI Automation 实时读取、`.fac` 解析、WASAPI 设备枚举、单次批量静默切换 |
| `ConfigStore.cs` | JSON 绑定配置读写与可选开机自启管理 |
| `build.ps1` | 生成 `app.ico` 并调用 `csc.exe` 一键编译 |
| `app.ico` | 多分辨率应用图标（16 / 32 / 48 / 256） |
| `Tests.cs` | 单元测试与只读实机检测工具（编译至临时目录运行） |

## 免责声明与许可

本项目为独立开源伴生工具，与 FxSound LLC 及相关定制版作者无官方关联，不包含任何 FxSound 二进制文件、预设或驱动程序。

采用 [MIT License](./LICENSE) 开源。
