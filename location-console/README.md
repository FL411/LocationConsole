# 虚拟定位控制台

启动 `LocationConsole.exe` 后，在左侧 **目标位置** 用 **地图选点** 回填经纬度，或直接输入十进制坐标（纬度在前，例如 `31.2304, 121.4737`）。检查海拔和水平精度后，点击 **应用位置**，再用右侧 **读取 Windows 位置** 单独核对。右侧另有检查 Sarab 状态和打开 Windows 位置权限的图标。使用结束后点击 **停用**；关闭窗口不会自动停用。控制台不会改变公网 IP 或 Wi-Fi，也不能更改使用独立位置来源的应用。

## 地图选点

点击 **地图选点**，拖动或用方向键平移、滚轮或 `+` / `−` 缩放。点击地图或点 **选地图中心**，核对 WGS 84 坐标后，点 **应用此位置**，按主窗口当前的海拔和水平精度应用。需要先调整参数，或当前不能写入驱动时，点 **仅填入**，只把经纬度带回主窗口。应用后可点 **读取 Windows 位置** 核对。

地图底图需要联网。只有打开地图窗口才向 [OpenStreetMap](https://www.openstreetmap.org/copyright) 请求当前视图的瓦片；瓦片编号会反映浏览的区域，程序不提交位置读回结果或精确选点坐标。底图未载入时可重载，也可关闭地图并继续手动输入。底图不参与 Sarab 应用、停用或 Windows 读回。

## Sarab：虚拟 GNSS

控制台只使用 Sarab，不依赖 Windows 设备门户或开发人员模式。控制台检查 `ROOT\SarabGnss` 设备是否存在、是否已由 Windows 启动、是否有设备问题，以及能否读取驱动开关。右上角的测试签名状态是独立提示，不是操作开关。正常打开 `LocationConsole.exe` 时，请确认 Windows 的管理员权限提示，无需右键提权。程序只调用经 SHA-256 校验的原版 Sarab v1.0.6 CLI；主程序不安装驱动。直接从工作区运行时，请使用可信目录，保持 `location-console` 与 `sarab` 目录在同一级。

## 驱动兼容性

Sarab v1.0.6 的原版驱动使用自签目录。已安装的驱动能否在关闭测试签名后继续工作，不能用来判断另一台电脑能否全新安装。系统不接受该驱动时，本项目不会更改启动配置、Secure Boot 或证书存储。分发条件和检查步骤见 [安装器发布说明](../installer/RELEASE.md)。

## 构建与检查

要求 x64 Windows 和 .NET Framework 4.8 或以上，不需要额外安装 .NET SDK。构建脚本从 NuGet 恢复并核对地图依赖的 SHA-256：GMap.NET 2.1.7、Newtonsoft.Json 13.0.4、System.Data.SQLite 2.0.4、SourceGear.sqlite3 3.53.4。运行时请保留 `LocationConsole.exe.config` 和 EXE 同目录的五份 DLL：`GMap.NET.Core.dll`、`GMap.NET.WindowsForms.dll`、`Newtonsoft.Json.dll`、`System.Data.SQLite.dll`、`e_sqlite3.dll`。第三方许可随安装包附带。

```powershell
& .\location-console\Build.ps1 --test --no-windows
```

无窗口检查覆盖坐标校验、Sarab 就绪和操作权限、地图选点与应用。需要检查窗体布局时去掉 `--no-windows`，使用本地测试瓦片；可另加 `--layout-96` 验证 96 DPI 布局、`--read-map` 验证一块在线瓦片、`--read-location` 验证 Windows 定位读回。测试不写入驱动，也不输出精确坐标。

参考：[PnP 驱动包目录签名](https://learn.microsoft.com/windows-hardware/drivers/install/catalog-files) · [驱动签名选项](https://learn.microsoft.com/windows-hardware/drivers/dashboard/driver-signing-offerings) · [Hardware Developer Program 注册](https://learn.microsoft.com/windows-hardware/drivers/dashboard/register-for-the-hardware-program) · [Windows TESTSIGNING](https://learn.microsoft.com/windows-hardware/drivers/install/the-testsigning-boot-configuration-option) · [OpenStreetMap 瓦片使用政策](https://operations.osmfoundation.org/policies/tiles/)。
