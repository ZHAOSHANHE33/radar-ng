# 系统雷达 v2（C# / .NET Framework 4.8）

仿软媒雷达的桌面横向监控条：CPU / 内存 / 上下行网速 / 罗技鼠标电量，
点击数值可降载 CPU、释放内存。全部 GDI+ 自绘，每像素透明分层窗口。

## 为什么用 C#

Python + PySide6 打包出来 38 MB（Qt6 那套 DLL 就要 25 MB），
换成 C# + .NET Framework 4.8（Win10 1903+ / Win11 系统自带，无需装运行库），
单文件 exe 只有几百 KB。

## 功能

| 项目 | 说明 |
|---|---|
| CPU | `GetSystemTimes` 差分，无性能计数器开销 |
| 内存 | `GlobalMemoryStatusEx` |
| 网速 | `NetworkInterface.GetIPv4Statistics` 差分，自动跳过虚拟网卡 |
| 电量 | HID++ 2.0（`hid.dll` + SetupAPI），支持 0x1004 / 0x1000 / 0x1001 |
| 点击 CPU 数值 | 高占用非关键进程降到 BelowNormal 优先级 |
| 点击内存数值 | `EmptyWorkingSet` 清理工作集 |
| 右键 | 设置面板（配色 / 网卡 / 透明度 / 显示项目） |
| 滚轮 | 调整整体透明度 |
| 托盘 | 显示隐藏 / 立即读电量 / 设置 / 退出 |

## 字体

`assets/OPPOSans-Subset.ttf` 是 OPPO Sans 4.0 的子集（原字体 21.7 MB → 297 KB），
只保留界面用到的 518 个字符，以嵌入资源方式编进 exe。

## 构建

```bash
dotnet build Radar.csproj -c Release
# 产物: bin/Release/net48/Radar.exe
```

## 配置

`%APPDATA%\RadarNG\config.ini`，首次运行自动生成。
