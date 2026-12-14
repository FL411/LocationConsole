# 虚拟定位控制台 · Location Console

Windows 11 x64 的桌面定位测试工具。可用地图或手动坐标设置 Sarab 虚拟 GNSS 位置，并单独读取 Windows 定位结果。它不改变 IP、Wi-Fi 或应用自行使用的其他定位来源。

## 安装和使用

- 有可用版本时，从 [GitHub Releases](https://github.com/FL411/LocationConsole/releases) 下载安装包。带 `Sarab-TestSigned` 后缀的 MSI 内含原版 Sarab v1.0.6 虚拟 GNSS 驱动，无需额外下载驱动。请先查看该版本的适用条件：Windows 必须允许加载该驱动；安装器不会导入测试证书、开启测试签名或更改 Secure Boot。
- 安装位置可选择默认目录，或系统 `Program Files` 下尚不存在的直接子目录。从开始菜单打开控制台，确认管理员权限提示。
- 用「地图选点」或手动输入纬度、经度，然后应用位置。点「读取 Windows 位置」核对结果；不再使用时点「停用」。地图底图需要联网，手动输入不需要底图。
- 卸载入口为 Windows「设置 → 应用 → 已安装的应用 → 虚拟定位控制台（Sarab 驱动版）」。安装器只移除本包拥有的组件，不接管已有的 Sarab 安装，也不删除 Windows 共享记录。若提示重启，请重启后再核对。

更多使用说明见 [控制台文档](location-console/README.md)。

### 驱动版安装失败时

确认安装包来源可信后，可在仓库根目录用 PowerShell 启动安装。将示例路径换成实际下载路径。脚本会在启动 Windows Installer 时请求管理员权限，保留安装向导并打印日志路径。

```powershell
& .\installer\Install-LocationConsole.ps1 -Package ".\LocationConsole-Setup-1.0.0-x64-Sarab-TestSigned.msi"
```

- 如果只下载了 MSI，可在管理员终端运行 `msiexec.exe /i ".\LocationConsole-Setup-1.0.0-x64-Sarab-TestSigned.msi" /norestart /L*V install.log`。普通启动后才同意 UAC 可能导致 WiX 解压临时目录时报错 5。
- 如果日志包含 `0x80131700`，请使用包含 CLR 启动配置修复的新版安装包。
- 如果出现 `0x800B0109`，说明 Windows 不信任驱动签名的根证书。管理员权限无法解决此问题，请向发布者获取正式签名驱动版。其他驱动错误可在 `%windir%\INF\setupapi.dev.log` 中查找最近一次 `SarabGnss.inf` 记录。

## 从源码构建

在 Windows 11 x64 上，从仓库根目录运行：

```powershell
& .\location-console\Build.ps1 --test --no-windows
```

该命令构建控制台并运行无窗口回归，不安装或写入驱动。构建使用系统自带的 .NET Framework 编译器，并从 NuGet 恢复哈希固定的依赖。

构建含驱动 MSI 时，再准备以下工具和依赖：

1. 下载 [WiX Toolset 3.14.1](https://github.com/wixtoolset/wix3/releases/tag/wix3141rtm) 的 `wix314-binaries.zip`，解压至 `installer/build/tools/wix3141`。该目录需要包含 `candle.exe`、`light.exe` 和带 `MakeSfxCA.exe` 的 `sdk` 子目录。
2. 下载 [Sarab v1.0.6](https://github.com/TheMRVX/sarab/releases/tag/v1.0.6) 的 `sarab-v1.0.6-x64.zip`，原样放到 `sarab/download/`，并将其中的 `SarabGnss.inf`、`SarabGnss.cat` 和 `SarabGnss.dll` 解压到 `sarab/app/`。如果要直接从源码目录运行控制台，也把其中的 `sarab.exe` 解压到 `sarab/app/`。不需要运行上游安装脚本来构建。
3. 运行 `& .\installer\Build-BundledSarab.ps1`。构建会校验 Sarab 输入，输出到 `installer/build/candidates/`。构建通过不等于目标机器的安装和卸载已验收；检查表见 [发布说明](installer/RELEASE.md)。

Sarab 由 [TheMRVX](https://github.com/TheMRVX/sarab) 开发，其源码和许可见上游项目。安装包附有第三方许可与声明。
