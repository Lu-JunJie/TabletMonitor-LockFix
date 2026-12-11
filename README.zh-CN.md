# TabletMonitor-LockFix

[English](README.md) | **简体中文**

![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg) ![Language: C%23](https://img.shields.io/badge/Language-C%23-512BD4.svg) ![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%20x64-0078D4.svg)

面向 [TabletMonitor](https://github.com/hpixsel/TabletMonitor) 的非官方 C#/.NET 扩展补丁，旨在解决 Windows 锁屏或自动息屏时 USB 扩展屏连接中断的问题。通过 .NET Startup Hook 在原版 Windows 程序启动时加载 DLL，无需替换原版可执行文件。

## 1. 项目背景与适用范围

使用 TabletMonitor 0.2.3 通过 USB 将平板作为扩展屏时，按下 `Win + L` 锁定 Windows，或者电脑长时间无操作导致显示器自动关闭，可能造成连接中断。解锁后，用户可能需要再次手动点击 **Connect**。

LockFix 的设计目标是在暂时无法采集桌面时尽量保留原 USB 会话。如果会话失效，则在普通桌面恢复后尝试重连原先已连接的同一 USB 设备。此外，补丁提供可选的虚拟显示器纯黑遮罩，以及有效 USB 会话期间的系统保持唤醒请求。

本项目不是 TabletMonitor 的替代品，不针对 Wi-Fi 断联，也不用于访问 Windows 安全桌面。

## 2. 环境要求与兼容性

| 项目 | 要求或适用范围 |
| --- | --- |
| 宿主软件 | TabletMonitor 0.2.3，Windows x64（`TabletMonitor-0.2.3-win-x64.exe`） |
| 宿主程序集 | `TabletMonitor`，程序集版本 `0.2.3.0` |
| 作者使用环境 | Windows 11 家庭版（Home），x64 |
| 连接方式 | 通过原版软件完成配置及授权的 USB 平板 |
| 补丁目标 | C#、`net10.0-windows`、WPF、x64 |
| 源码编译 | .NET 10 SDK，包含 Windows Desktop 目标框架支持 |

补丁依赖指定宿主构建的私有成员。其他软件版本、修改版、处理器架构及 Windows 版本的兼容性尚未建立。作者使用环境不代表完整兼容性测试矩阵；编译成功也不等同于运行验证通过。

## 3. 下载与安装

1. 从 [TabletMonitor Releases](https://github.com/hpixsel/TabletMonitor/releases) 下载对应的 Windows 可执行文件，先按原版软件指引完成平板配置和 USB 授权。作者使用的 Windows EXE 内置平板端 APK，具体操作以原版软件为准。
2. 如果本仓库 Releases 已提供二进制包，获取其中的 `Start.bat` 和 `TabletMonitorLockFix.dll`；否则按照下文从源码编译。
3. 完全退出 TabletMonitor，包括托盘后台进程。自行创建具有写入权限的安装目录，将补丁两个文件放在原版 EXE 同一目录。

```text
TabletMonitor/
├── TabletMonitor-0.2.3-win-x64.exe
├── Start.bat
└── TabletMonitorLockFix.dll
```

`Start.bat` 也接受备用文件名 `TabletMonitor.exe`，但将其他版本改名并不能使其兼容。可使用 `%LOCALAPPDATA%\Programs\TabletMonitor` 等用户可写目录，避免不必要的管理员权限；已有安装目录可写时也可以直接使用。不要混用不同发布包中的文件。

4. 双击 `Start.bat`。脚本检查当前会话是否已有 TabletMonitor 进程，为本次启动设置 `DOTNET_STARTUP_HOOKS` 并启动宿主。直接双击原 EXE 通常不会加载补丁。
5. 在原版软件中使用 USB 连接平板。检查 `%LOCALAPPDATA%\TabletMonitorLockFix\LockFix.log` 是否出现 `HOOK ENTER`、`HOST CONTRACT OK`、`MONITOR ACTIVE`；连接后检查 `CAPTURE GUARD ACTIVE` 或相应回退提示。

无需设置机器全局启动钩子环境变量。.NET SDK 用于编译源码，并非仅复制文件的必要条件；运行仍依赖原版宿主兼容的 .NET 运行时及 Windows Desktop 组件。

## 4. 日常使用建议

- 按照作者使用经验，在 TabletMonitor 内设置分辨率、缩放和帧率，不要在使用扩展屏时绕过原版软件单独修改这些 Windows 设置。
- 确认连接方式为 USB。若原版的 **Connect automatically** 自动选择 Wi-Fi 并影响 USB 使用，可以关闭该选项。
- 静态画面的帧率可能显示为 0，这不一定意味着断联。应通过变化的画面判断连接状态。
- 使用 `Win + L` 锁屏并解锁，确认平板重新显示动态内容；另行测试自动息屏。保留原会话与成功自动重连是两种不同的结果。
- 纯黑遮罩属于尽力而为，不会关闭平板物理面板，不保证黑帧送达，也不是隐私或安全边界。不要依赖遮罩隐藏敏感内容。
- 有效 USB 会话期间，补丁请求系统保持唤醒，但不要求显示器常亮。这可能增加耗电。主动睡眠、休眠、合盖及拔出 USB 仍可能造成断联。

### Windows 登录自启动（可选）

为 `Start.bat` 创建快捷方式。按 `Win + R`，输入 `shell:startup`，将快捷方式复制到打开的目录中。这样在当前用户下次登录时启动，而不是在登录前启动。若希望所有用户登录时启动，可使用 `shell:common startup`，可能需要额外权限。启动快捷方式不保证自动连接 USB，仍取决于原版软件的设备可用性、授权及连接设置。

## 5. 从源码编译

在 Windows x64 上安装 [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)，确认已安装的 SDK 包含以 `10.0.` 开头的版本：

```powershell
dotnet --list-sdks
dotnet --info
where.exe dotnet
```

在仓库根目录运行：

```powershell
.\Build.bat
```

脚本调用 `Build.ps1`，清理旧的 `output/` 和 `artifacts/build/`，以 Release 模式编译 `Hook/LockFix.csproj`，复制两个部署文件并打印 DLL 的 SHA-256 哈希。执行前请备份需要保留的旧构建产物。预期输出：

```text
output/
├── Start.bat
└── TabletMonitorLockFix.dll
```

工程未声明第三方 NuGet 包引用，但 SDK 引用包及还原环境仍可能是必要条件。使用 VS Code 审阅或修改源码时，打开 `TabletMonitor-LockFix.code-workspace` 即可，默认构建任务调用相同的 PowerShell 构建脚本。

## 6. 可选配置

以下开关仅在值为字符串 `1` 时启用。编辑本地 `Start.bat`，在 `start "" "%APP%"` 之前插入所需的 `set` 命令，然后重启宿主。不设置其他开关即可保持默认行为。

| 环境变量 | 设为 `1` 后的行为 |
| --- | --- |
| `TABLETMONITOR_LOCKFIX_LEGACY_RESUME` | 禁用 FastResume，保留采集保护和原版正常重试路径。 |
| `TABLETMONITOR_LOCKFIX_NO_BLANK` | 禁用虚拟显示器纯黑遮罩及相关刷新请求。 |
| `TABLETMONITOR_LOCKFIX_ALLOW_SLEEP` | 禁用补丁的系统保持唤醒请求，沿用正常 Windows 电源策略。 |

示例：

```bat
set "TABLETMONITOR_LOCKFIX_ALLOW_SLEEP=1"
```

## 7. 技术架构概览

Startup Hook 校验宿主并初始化 WPF 会话监控器。监控器综合处理 Windows 锁屏、显示电源和系统挂起通知。采集保护仅在这些中断期间延迟特定采集错误；恢复要求阻塞解除且普通 `Default` 输入桌面可用。FastResume 复用原采集线程及宿主管线，无法启用时仍可使用原版正常重试路径。若 USB 会话失效，则通过宿主连接方法对原先符合条件的设备进行有限次数恢复。

补丁未实现独立的采集编码管线，也不修改原版可执行文件。基于反射的适配依赖指定宿主版本，仍存在运行兼容性和时序风险。

## 8. 故障排查与卸载

| 现象 | 优先检查 |
| --- | --- |
| 补丁没有加载 | 确认两个文件与正确 EXE 同目录；退出当前会话中的所有实例并运行 `Start.bat`。 |
| 宿主校验失败 | 检查 `UNSUPPORTED HOST OR ARGUMENTS` 或 `HOOK FAILED`，使用指定原版构建。 |
| 平板无法恢复 | 确认 USB、普通桌面及两份日志；可尝试采集保护回退开关进行诊断。 |
| 遮罩闪烁或持续黑屏 | 重启前尝试设置 `TABLETMONITOR_LOCKFIX_NO_BLANK=1`。 |
| 电脑一直保持唤醒 | 可能是预期的保活请求；使用 `TABLETMONITOR_LOCKFIX_ALLOW_SLEEP=1` 关闭该功能。 |

日志位置：

- 补丁：`%LOCALAPPDATA%\TabletMonitorLockFix\LockFix.log`
- 补丁轮换日志：`%LOCALAPPDATA%\TabletMonitorLockFix\LockFix.previous.log`
- 原版日志（根据工程文档）：`%LOCALAPPDATA%\TabletMonitor\log.txt`

卸载时完全退出宿主，移除 `Start.bat` 和 `TabletMonitorLockFix.dll`，删除为补丁创建的自启动快捷方式，随后直接运行原版 EXE。可在保留诊断证据后删除补丁日志。不要把原版 EXE 或原版应用数据作为补丁卸载对象。

## 9. 技术文档与贡献

详细技术文档目前以简体中文提供：

- [架构与实现原理](docs/01-架构与实现原理.md)
- [开发编译与调试](docs/02-开发编译与调试.md)
- [测试与故障排查](docs/03-测试与故障排查.md)

反馈问题时请提供准确的宿主文件名及构建信息、Windows 版本及内部版本号、USB 连接情况、复现步骤、操作时间、相关配置开关以及脱敏后的两份日志。公开前请移除设备标识及敏感内容。代码贡献应保留宿主校验、设备匹配、普通桌面门控及资源清理机制。测试文档中的验收清单描述的是预期结果，不代表已经完成的测试。

## 10. 开源协议与致谢

LockFix 采用 [MIT License](LICENSE)。原版 [TabletMonitor](https://github.com/hpixsel/TabletMonitor) 由其开发者独立维护；本补丁是非官方第三方项目，不代表原作者，也不暗示原作者认可或合作。原版程序及其依赖应从各自来源获取并遵守相应许可证。

补丁按现状提供。请仅连接有权使用的设备；若出现异常显示、输入、电源或连接行为，应停止使用补丁。
