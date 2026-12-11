# 雷达（Radar）— 桌面系统监控悬浮条

> 仿软媒雷达的横向紧凑条：**CPU / 内存 / 上下行网速 / 罗技鼠标电量**，点 CPU 数值降载、点内存数值释放。
> 全部 GDI+ 自绘 + 每像素透明分层窗口，单文件 exe ≈ 405 KB，**无 .NET 之外任何依赖**，不需要安装运行库（Win10 1903+ / Win11 自带 .NET Framework 4.8）。

本文件面向**接手的开发者或 AI**：包含架构、坐标系、UI 规格、配置项、HID++ 协议细节、以及一堆"改了会踩坑"的不变量。**动手改代码前请先读第 7 节的不变量清单。**

---

## 1. 项目现状

| 项 | 值 |
|---|---|
| 语言 / 框架 | C# / .NET Framework 4.8（`net48`），WinForms 仅为壳，界面全自绘 |
| 代码量 | `Core.cs` 866 行 / `UI.cs` 963 行 / `Program.cs` 231 行 |
| 产物 | GitHub Actions artifact 里的 `Radar.exe`，约 405 KB（字体已内嵌，414,208 字节，随提交小幅浮动） |
| 交付位置 | `C:\Users\18062\Desktop\radar\雷达.exe`（替换这个文件即为更新） |
| 配置 | `%APPDATA%\RadarNG\config.ini`（首次运行自动生成） |
| 单实例 | 互斥量 `RadarNG_SingleInstance_7A3F`，第二个实例直接退出 |
| 远程仓库 | `github.com/ZHAOSHANHE33/radar-ng`，构建 workflow：`.github/workflows/build-cs.yml` |

历史包袱：`radar_ng/`（上级目录）是**已废弃的 Python + PySide6 版本**，打包 38 MB，只作备份，不要再改。`_fix*.py`、`_layout_patch.py`、`_dock_v2.py`、`_render_design.py`、`DESIGN_V4*` 都是一次性脚本/设计稿，可删。

---

## 2. 文件职责

| 文件 | 内容 |
|---|---|
| `Core.cs` | `Nat`（user32/gdi32/setupapi/hid 的 P/Invoke）、`Fonts`（内嵌字体加载）、`Theme`（5 套配色）、`Dw`（绘制辅助：Squircle / **Pill** / SoftShadow / Card / Text / Measure）、`SysMon`（CPU/内存采样）、`NetStat`（网速差分 + 虚拟网卡过滤）、`BatteryInfo` + `Logi`（HID++ 电量）、`Ops`（降载 CPU / 释放内存）、`AutoStart`（注册表自启） |
| `UI.cs` | `LayeredForm`（分层窗口基类，`UpdateLayeredWindow` 推送位图）、`BarForm`（悬浮条：采样、绘制、贴边收起、点击/拖拽/滚轮）、`SettingsForm`（设置面板） |
| `Program.cs` | `AppCfg`（ini 读写）、程序入口、单实例互斥与"二次启动唤出"、电量后台线程。**没有托盘图标**（见第 6 节） |
| `Radar.csproj` | `net48` / `WinExe` / `AnyCPU` / `Prefer32Bit=false` / 内嵌 `assets/OPPOSans-Subset.ttf` / `Microsoft.NETFramework.ReferenceAssemblies` 包（让非 Windows 也能编译） |
| `app.manifest` + `app.ico` | DPI 感知声明 + 图标 |
| `assets/OPPOSans-Subset.ttf` | OPPO Sans 4.0 子集，21.7 MB → 297 KB，只保留界面用到的字符，family 名 "OPPO Sans 4.0" |

---

## 3. 构建 / 发布链路

### 本地构建（可选）

> 便携版 SDK（原来的 `.dotnet/`，714 MB）已删除省空间。要恢复本地编译，二选一：
> - 装机：`winget install Microsoft.DotNet.SDK.8`，然后 `dotnet build Radar.csproj -c Release -p:DebugType=none -p:DebugSymbols=false`
> - 便携：`curl -L https://dot.net/v1/dotnet-install.ps1 -o dotnet-install.ps1` 后 `./dotnet-install.ps1 -Channel 8.0 -InstallDir .dotnet`

```bash
cd radar_cs
dotnet build Radar.csproj -c Release -p:DebugType=none -p:DebugSymbols=false
# 产物: bin/Release/net48/Radar.exe
```

注意：直接用系统 `MSBuild.exe` / `csc.exe` 可能被安全策略拦截，用 `dotnet build` 即可。**没有 SDK 时直接走下面的 GitHub Actions。**

### GitHub Actions（用于"官方产物"）

push 到 `main` 且改动命中 `radar_cs/**` 或 workflow 文件时自动触发，也可手动 `workflow_dispatch`：

```
dotnet build Radar.csproj -c Release → 上传 artifact "Radar-CS"（路径 radar_cs/bin/Release/net48/Radar.exe）
```

`_push.py` 是现成的推送器（走 Contents API，逐个文件 PUT 后 dispatch），`_watch.py` 是老版本的轮询+下载脚本。下载 artifact 时**遇到 302 到 objects.githubusercontent.com 必须去掉 Authorization 头**，否则 401（已踩过）。

> 2026-12-11 曾出现全部 `startup_failure`（连最小 workflow 也失败），是 GitHub 侧临时故障，重试即恢复；遇到同类现象先怀疑平台，不要改代码。

### 打 tag 自动发版

workflow 增加 `push: tags: ['v*']`，tag 构建会在编译后自动建 Release 并挂上 exe（`softprops/action-gh-release`，需要 `permissions: contents: write`）：

```
git tag v2.1.0 && git push origin v2.1.0      # 或走 API 创建 refs/tags/v2.1.0
```

- 版本号由 `Resolve version` 步骤从 tag 名解析（`v2.1.0` → `Version=2.1.0`、`FileVersion=2.1.0.0`），通过 `-p:` 传给 msbuild，**不用改 csproj**。分支构建回落成 csproj 里的基线版本。
- Release 正文 = 固定功能/使用模板 + `git log <上一个 tag>..HEAD` 生成的更新列表（`fetch-depth: 0` 才能拿到 tag 历史）。
- 坑：GitHub 对 **tag push 不评估 `paths` 过滤**，所以 `paths` 和 `tags` 可以同时写，不会互相挡住；但只写 `paths` 时 tag 不会触发。

### 部署

把新 exe 复制到 `C:\Users\18062\Desktop\radar\雷达.exe`（覆盖），杀掉旧进程再启动。注册表自启项在程序下次启动时自动指向新路径，无需手工改。

---

## 4. 绘制模型（理解这层才能改 UI）

1. **坐标系**：所有尺寸常量都是 **96 DPI 基准值**，绘制时统一乘 `S`（`S = DeviceDpi / 96f`）。改尺寸只改常量，不要写死像素。
2. **每帧流程**：`Timer.Tick → Sample() → Render() → Push()`。
   - `Sample()` 只更新数值（CPU/内存/网速），`Render()` 清空 `Bitmap Canvas` 后整体重绘，`Push()` 用 `UpdateLayeredWindow(ULW_ALPHA)` 把位图贴到屏幕上。
   - 没有控件树、没有布局引擎：**所有位置都是手算坐标**。
3. **窗口样式**：`WS_EX_LAYERED | WS_EX_TOOLWINDOW`（不进 Alt+Tab、不占任务栏），`FormBorderStyle.None`，`BackColor = Black` 只为让 DWM 不画背景，真实内容全靠 `Canvas` 位图。
4. **画布尺寸**：`NewCanvas(w,h)` 会同时改 `ClientSize`。位图尺寸必须等于窗口客户区，否则 `UpdateLayeredWindow` 会拉伸/裁剪。内容变化（比如关掉电量段）必须重新 `ApplySize()`。
5. **整体透明度**：`GlobalAlpha`（0-255）作用于 `BLENDFUNCTION.SourceConstantAlpha`，与位图 per-pixel alpha 叠加。悬浮条由 `Cfg.Opacity` 驱动（35-100%），设置面板固定 255。

---

## 5. UI 规格

### 悬浮条（`BarForm`，96 DPI 基准）

| 常量 | 值 | 说明 |
|---|---|---|
| `CARD_H` | 42 | 卡片高度 |
| `PAD_L` / `PAD_R` | 9 / 7 | 左右内边距 |
| `SEG_GAP` | 7 | 竖分割线两侧留白 |
| `RING_D` | 30 | 电量环外径 |
| `SHADOW_L/T/R/B` | 7/6/7/9 | 窗口留给阴影的边距，卡片圆角 14 |
| `STRIP_W` | 8 | 贴边收起后露出的细条宽度 |

**布局槽宽是"固定"的**：`MeasureSlots()` 用样本字符串（`"100%"`、`"↓ 88.88 M/s"`、`"CPU"`+圆点）算出 `_slotCpu/_slotMem/_slotNet`，各区块在槽内居中绘制。
👉 这样 `9%` 和 `100%` 切换时整条宽度和相邻区块不会左右跳动——**改文字/字号必须同步改样本字符串**，否则会重现"数值位数变化导致抖动"这个 bug。

字号：标签 10.5 / 数值 18 粗 / 流量 10.5 / 环内 11.5 粗（数值超宽时降到 15 粗）。

顺序（左→右）：`CPU` → 竖线 → `内存` → 竖线 → `↑ 上行`（上排，Sub 色）/ `↓ 下行`（下排，Title 色）→ 竖线 → 电量环。
无"网络"字样，只有 ↑↓ 箭头；环内显示百分比，`--` 表示未检测到。

### 设置面板（`SettingsForm`）

`CARD_W = 234`、`CARD_H = 396`，卡片内边距 11，圆角 16，窗口四周各留 8 给阴影。
四组 + 底部按钮，高度分别是 `h1=91`（3 行开关）、`h2=54`（配色 5 个圆点）、`h3=76`（网卡 + 透明度滑杆）、`h4=80`（显示项目 2×2），按钮高 32。
**`CARD_H` 与内部高度是手工联动的**：增加一行就同时加高度，否则底部空白/溢出。

### 开关（照软媒雷达逐像素复刻，勿随意改）

| 项 | 值 |
|---|---|
| 胶囊 | 43 × 23，端点半径 11.5（**必须用 `Dw.Pill()`**，两端正半圆） |
| 开 / 关轨道 | `#2D97DE` / `#A9A9A9`，实心无渐变 |
| 白球 | 直径 19，内缩 2（左端/右端贴边）；外圈 1px、alpha 30 的暗边 |
| 行距 | 胶囊垂直间距 5（`TG_GAP`），行 pitch = 28 |

`Dw.Squircle()` 是**超椭圆（n=4）**，画胶囊会显方；按钮/胶囊一律用 `Dw.Pill()`。

---

## 6. 交互与状态机

| 操作 | 行为 |
|---|---|
| 左键点 CPU 槽 | `TriggerCpu()`：把占用最高、非关键的前 6 个进程降到 `BelowNormal`，结果用气泡报出（先「正在降载中」，再「已降载 N 个进程 / 预计 CPU 占用 -X%」） |
| 左键点内存槽 | `TriggerMem()`：对所有进程 `EmptyWorkingSet`（白名单跳过系统关键进程），气泡报「释放 192.3 MB / 清理 N 个进程的工作集」 |
| 双击 CPU / 内存 | 同 `TriggerCpu()` |
| 双击流量段 | 打开「进程网速」列表窗口（`NetListForm`），首次打开会弹 UAC 启动提权采集器 |
| 右键 | 打开设置面板（`OnDeactivate` 自动关闭，但改配置期间 `_busy=true` 时不关） |
| 滚轮 | 透明度 35↔100，步进 4，立即落盘 |
| 左键拖动 | 位移 > 2px 才判定为拖拽；松手`SavePos()` + `TryDock()` |
| 面板底部「关闭」 | `Application.Exit()`，程序整体退出（自启项保留，下次开机照常起来） |

### 点击反馈气泡（`ToastForm`）

点击 CPU / 内存后的详细结果不再挤在条内（原来的 `-18%`、`+192M` 角标已删除），改为软媒雷达那种「气球提示」：

| 项 | 规格（96 DPI 基准） |
|---|---|
| 外形 | 白色圆角矩形，圆角 9，1px 描边 `#DCE4F0`（深色主题改半透明白），下方 7px 三角 |
| 尺寸 | 高 48（两行文字）+ 三角 7；宽 = max(两行文字宽) + 28，最小 88 |
| 字号 | 主行 12.5 粗、副行 9.5，均居中 |
| 三角指向 | `_ptrX` = 被点槽位中心（`_hitCpu` / `_hitMem` 的 x 中心），水平不足时夹到离边 13px 以内 |
| 位置 | 默认条上方 8px；上方放不下（`top < screen.Top + gap`）自动翻到条下方，三角朝上 |
| 动效 | 90ms 淡入（alpha 150→255）→ 停留 1700ms → 240ms 淡出 → `Hide()` |
| 焦点 | `WS_EX_NOACTIVATE` + `ShowWithoutActivation = true`，弹出**不抢焦点**，不进任务栏 / Alt+Tab |

实现要点：

- 复用单个实例（`BarForm._toast`）。连点第二次进来 `_phase` 直接设 1（停留态），不会重新从半透明淡入，避免闪一下。
- 文案诚实性：CPU 降优先级**不会**让占用凭空减少，所以副行必须写「预计」；没有可操作对象时不硬凑成功文案，改为「暂无可降载的进程」/「暂无可释放的内存」。
- 内存数字来自 `Ops.ReleaseMemory` 前后两次系统总占用差（≥512 KB 才报「释放 x.x MB」，否则视为无可释放）。

### 进程网速列表（`NetListForm` + `NetMon`，双击流量段）

软媒“网络监控”里按进程列下载/上传速度的实现。Windows **没有免提权的每进程实时网速 API**，所以采用**按需提权子进程 + ETW**：

| 角色 | 做什么 |
|---|---|
| 主程序（始终非提权） | 双击流量段 → `NetListForm`；`ProcessStartInfo.Verb = "runas"` 启动同一个 exe 的 `--netmon <pipe> <parentPid>`；1s 刷新列表，关窗写 `X` 结束采集 |
| `--netmon` 子进程（提权） | 命名管道服务端 → `StartTraceW` 开实时会话 `RadarNGNetMon7A3F` → `EnableTraceEx2` 启用 `Microsoft-Windows-Kernel-Network` → `ProcessTrace` 回调按 PID 累加字节 → 每 500ms 推送增量 |

**ETW 关键参数**（写死在 `NetMon.cs`，改之前先查微软文档）：

- Provider GUID：`7dd42a49-5329-4832-8dfd-43d979153a88`
- Keyword：`0x8000000000000030`（IPv4 `0x10` | IPv6 `0x20`），Level 4
- 发送事件 ID：10 / 26（TCPv4/v6）、42 / 58（UDPv4/v6）；接收：11 / 27、43 / 59
- UserData 前 8 字节是 `PID (UInt32)` + `size (UInt32)`，直接读；不要用 header 里的 ProcessId（可能是系统进程）
- x64 偏移：`EVENT_RECORD` 的 `EventDescriptor.Id@40`、`UserDataLength@86`、`UserData@96`；`EVENT_TRACE_PROPERTIES` 的 `LoggerNameOffset@116`；`EVENT_TRACE_LOGFILEW` 的 `EventRecordCallback@496`
- `PROCESS_TRACE_MODE_REAL_TIME(0x100) | PROCESS_TRACE_MODE_EVENT_RECORD(0x10000000)` —— 后者是高比特位，写成 `0x20` 会导致一个事件都收不到

**故障排查**：采集器把运行日志写到 `%LOCALAPPDATA%\RadarNG\netmon.log`（StartTrace / EnableTraceEx2 / OpenTrace 每步的错误码都在里面）。列表标题的状态有「正在连接 / 采集中 / 已取消 / 采集器已断开 / ERR|…」。UAC 点“否”会显示「已取消」，不影响主程序；点云栓图标重新打开即可再试。上次会话残留时 `StartTrace` 会返回 1830，代码会先 `ControlTrace(STOP)` 再重试。

**已知边界**：① 每次打开都要过一次 UAC（想去掉就得装计划任务，破坏绿色属性）；② 采集器在父进程退出后才结束，关列表窗只是停推数据；③ 子进程拿不到管理员权限时列表显示 `ERR|无法启动系统追踪（错误 5）`；④ ETW 是包级统计，与网卡计数器会有一点偏差（重传、回环、UDP 短包）。

### 没有托盘图标（照软媒雷达的做法）

早期版本用 `NotifyIcon` 承担"程序存在证明 + 菜单入口 + 退出"，现在全部去掉：

- 退出只有一条路：右键悬浮条 → 面板底部「关闭」。
- 面板里所有开关**都是即时生效**：改完立刻 `Commit()`（`Cfg.Save()` + `BarForm.Reload()`），没有"完成/取消"，关掉面板不会丢改动。拖动透明度滑块时只应用不落盘，松手才写文件。
- 「在任务栏显示」默认关（`ShowInTaskbar=false` + `WS_EX_TOOLWINDOW`）。打开后 `CreateParams` 改回 `WS_EX_APPWINDOW`，任务栏出现按钮 —— 这是"窗口跑到屏幕外找不回来"的兜底。
- 「重置位置」在"显示项目"标题行右侧，把窗口挪回主屏右上角并落盘。
- **二次启动唤出**：`RadarNG_Wake_7A3F` 是一个 `EventWaitHandle`。第二个实例拿不到 Mutex 时不静默退出，而是 `Set()` 这个事件后自己退出；第一个实例的 `radar-wake` 线程收到后调 `form.WakeUp()`（`Show` → 展开贴边态 → `IsOnScreen()` 不成立则 `ResetPosition()` → `Activate`）。
- 启动时 `OnShown` 也会 `IsOnScreen()` 校验一次，拔掉外接屏/改过分辨率不会把窗口丢在屏幕外。

**贴边收起**（`Cfg.EdgeCollapse`）：`_hover` 定时器 150 ms 轮询鼠标位置。拖到距屏幕左右边缘 ≤14px 时 `_docked=true` 并立刻收成 8px 细条；鼠标进入细条即展开；移出连续 3 个 tick（约 450 ms）再收起。`_dockLeftD` 记录贴的是哪一边。收起态由 `DrawCollapsed()` 单独绘制（只有一条渐变细条）。

---

## 7. 不变量 / 踩坑清单（改代码前必读）

1. **胶囊圆角**：用 `Dw.Pill()`，不要用 `Dw.Squircle()`。超椭圆两端会偏方（用户为此返工过一次）。
2. **槽宽固定**：`MeasureSlots()` 的样本字符串必须覆盖最大宽度，否则数值位数变化时整条会抖。
3. **`CARD_H` 与内部布局手工联动**：改任何一组 `hN` 都要同步 `CARD_H`，然后用截图确认底部不空/不溢出。
4. **`NewCanvas` 会改 `ClientSize`**：内容是动态宽度，`Cfg.ShowBattery=false` 时必须重新 `ApplySize()`，否则窗口比内容宽（历史 bug）。
5. **DPI**：`app.manifest` 声明 `PerMonitorV2`，运行时再 `SetProcessDpiAwareness(2)` 兜底（必须在建窗之前）；所有坐标乘 `S = DeviceDpi / 96f`；`DeviceDpi` 在窗口创建后才有值。
   **换屏/改缩放**由 `WM_DPICHANGED (0x02E0)` → `Relayout()` 处理：`ApplySize()` → 贴边态 `SetDockOpen()` → `Render()/Push()`；设置面板对应 `EnsureSize() + Render()`。漏了这段的话，把窗口拖到另一块不同缩放的屏上会按新 `S` 画、但画布还是旧尺寸，表现为内容被裁 / 留白。
6. **透明窗口不要用 `BackColor`/`OnPaint`**：`OnPaint` 被禁用，一切走 `Canvas` + `Push()`。想局部刷新也只能整帧重绘。
7. **字体**：`Fonts.Get(px)` 返回 `GraphicsUnit.Pixel` 字号；字体子集缺字会 fallback 到微软雅黑（字形不一致但不会乱码）。新增中文文案后需要重新跑子集化，否则可能缺字。
8. **配置字段与 `AppCfg`**：加字段必须同时改 `Load()` 的 switch、`Save()` 的行数组，否则不落盘；字段名用下划线风格。
9. **注册表自启**：值名固定 `RadarNG`，路径**带引号**；`AutoStart.Sync()` 在启动时对齐（路径变了自动改写，关掉了自动删除）。
10. **单实例互斥 + 唤出**：调试时若发现"启动没反应"，先看是否已有实例在跑；已有实例会被 `RadarNG_Wake_7A3F` 事件叫到前台，所以第二次启动**不是**没反应。
11. **`ShowInTaskbar` 只能在 `CreateParams` 里成对处理**：`WS_EX_TOOLWINDOW` 和 `WS_EX_APPWINDOW` 必须二选一，同时带上会被 TOOLWINDOW 吃掉（窗口就永远不进任务栏）。
12. **改配置会短暂抢焦点**：`Reload()` 里切任务栏样式会重建窗口，`SettingsForm` 必须靠 `_busy` 挡住 `OnDeactivate → Close()`，否则点一下开关面板就没了。

13. **气泡必须是独立窗口且不抢焦点**：`ToastForm` 继承 `LayeredForm`、加 `WS_EX_NOACTIVATE` + `ShowWithoutActivation`。若改成在 `BarForm` 里画，气泡会超出条子的画布被裁掉；若忘了 `NOACTIVATE`，点击后焦点会从当前窗口被抢走（打字时尤其明显）。
14. **气泡文案的每个汉字都必须在字体子集里**：`assets/OPPOSans-Subset.ttf` 只有 518 个字形，缺字会 fallback 到微软雅黑（字形不一致）。加文案前用 `fontTools` 查 `getBestCmap()`，已知缺：`较`、`档`、`没`、`缩`、`−`(U+2212)、`…`(U+2026)；要么换词，要么重新跑子集化。
15. **圆角用哪个函数**：胶囊（开关、按钮）用 `Dw.Pill()`，普通圆角矩形（气泡）用 `Dw.RoundRect()`，`Dw.Squircle()` 是超椭圆（曲线偏方，已被用户否过一次）。
16. **提权子进程不要碰单实例互斥**：`Program.Main(string[] args)` 必须先处理 `--netmon`，再创建 `RadarNG_SingleInstance_7A3F`，否则子进程会当成“第二次双击”直接退出，列表永远停在「正在连接」。
17. **新增中文文案先查字体子集**：518 字形里没有 `提`、`权`、`双`、`槽`、`络`、`活`、`启`、`称`、`闭`、`较`、`档`、`没`、`缩`、`−`(U+2212)、`…`(U+2026)。列表/气泡文案已改用「已取消」「点流量段可再开」「退出」等替代说法。
---

## 8. 配置项（`%APPDATA%\RadarNG\config.ini`）

| 键 | 默认 | 说明 |
|---|---|---|
| `theme` | 0 | 0 水生蓝 / 1 曜石黑 / 2 霞光粉 / 3 薄荷青 / 4 暖阳橙 |
| `opacity` | 100 | 35-100，作用到 `GlobalAlpha` |
| `always_on_top` | true | `TopMost` |
| `lock_pos` | false | 预留（当前未使用） |
| `edge_collapse` | false→true | 贴边收起 |
| `show_cpu` / `show_mem` / `show_net` / `show_battery` | true | 分段显隐 |
| `auto_start` | true | 开机自启（写注册表） |
| `show_taskbar` | false | 在任务栏显示按钮（`WS_EX_APPWINDOW`），窗口丢失时的兜底 |
| `nic` | 空 | 空=自动挑网卡，否则用网卡名（`NetStat.ListNics()` 的返回值） |
| `refresh_ms` | 1000 | 采样间隔，最小 400 |
| `ui_scale` | 0 | 界面倍率：0=自动（完全跟随系统 DPI 缩放，与原版观感一致），1 / 1.25 / 1.5 / 2=手动；设置面板「界面大小」点击循环。4K 上想更大手动选档即可 |
| `x` / `y` | -1 | 上次位置，负数=默认放右上角 |

---

## 9. 罗技电量（HID++ 2.0，手写实现，无 hidapi 依赖）

### 实现路径（`Logi.Read()`）

1. `SetupDiGetClassDevs(HID)` 枚举所有 HID 接口 → `CreateFile` → `HidD_GetAttributes` 过滤 `VID == 0x046D`。
2. 逐个打开，设备索引依次试 `0x01,0x02,0x03`（Unified Receiver 的三个通道），找不到再试 `0x04,0x05,0x06,0xFF,0x00`。
3. 每个索引按 feature 顺序尝试：

| Feature | 函数 | 解析 | 说明 |
|---|---|---|---|
| `0x1004` UnifiedBattery | func 1 | `percent=r[4]`，`charging=r[5]&0x01` | 优先，现代设备 |
| `0x1000` BatteryStatus | func 0 | `percent=r[4]`，`charging=r[5]&0x04` | 老设备 |
| `0x1001` BatteryVoltage | func 0 | `mv=(r[4]<<8)|r[5]`，按电压曲线插值成百分比 | 兜底，`Source="0x1001估算"` |

4. 报文格式：long report `0x11`，20 字节。**byte3 高 4 位是 function、低 4 位是 software id**（`(func<<4)|swId`，`swId=0x0B`）；写反会收到 `feature=0xFF / error=0x07 (InvalidFunctionId)`，表现为"完全读不到电量"。
5. feature index 必须通过 `0x0000` 的 **function 0** 查询；function 1 返回的是协议版本 `4.2`，早期版本误把它当索引，导致 0x1001 被解析成 4，同样读不到。索引 0 = 该设备不支持此 feature（G502 LIGHTSPEED 就没有 0x1004/0x1000，只有 0x1001）。
6. 应答数据从 byte4 起；状态字节在 **byte6**（0x1000/0x1004：1/2/4 表示充电中/近满/慢充；0x1001：bit7 外接电源、低 2 位 00 表示充电中）。byte5 是粗档位，不是状态。
7. HID 必须按枚举到的 **path** 打开（同一接收器有多个集合，只有 usage page `0xFF00` 的厂商集合走 HID++）；读写用 overlapped + `CancelIoEx` 超时，鼠标休眠时不能同步阻塞。

### 状态机（`BatteryMonitor`，参照两个开源项目后自行设计）

`Logi.Read(out bool logiPresent)` 只负责"读到什么"；**判状态的是 `BatteryMonitor.Update(reading, logiPresent)`**：

| 状态 | 触发条件 | 环的显示 | tooltip |
|---|---|---|---|
| `Charging` | 读到数据且 `charging == true` | 绿色进度环 + **百分比旁一枚闪电** | `G502 37% 充电中，约 42%/小时` |
| `Online` | 读到数据 | ≤15% 红、≤30% 橙、否则绿 | `G502 87%`（低电时加"（低电量）"） |
| `Sleeping` | 有接收器但读不到，且失联时长 < `OffAfter`(5 min) | **灰色虚线圈** + 淡显最后读数 | `G502 休眠中（最后 42%），动一下鼠标即可唤醒` |
| `Off` | 有接收器、失联 ≥ 5 min（或从未读到过） | 极淡实环 + `--` | `G502 已关闭或超出范围（最后 42%）` |
| `NoReceiver` | 一个罗技 HID 接口都没枚举到 | 浅灰环 + `--` | `未检测到罗技接收器…` |

要点：
- **休眠 ≠ 0%**：休眠时继续显示最后已知值（淡显），不会突然变成 `--` 或 0。
- **充电时电压虚高问题**：0x1001 在插电后会把电压拉到浮充电压（~4.2V），电压曲线必然算出 100%，与 G HUB 的真实电量差几十个百分点。Solaar 同样无解（电压法固有缺陷）。处理办法：**充电期间不用瞬时电压**，改为「插电瞬间的真实电量 + 时长 × ~40%/小时」线性估算，封顶 99%；只有固件明确报满（flags 低 3 位 = 1）才显示 100%。tooltip 明确标注"按时间估算，非实时电压"。判断真实电量请拔电后看电压读数。
- **充电速率**：`RatePerHour` 仍由采样差估算，仅作参考展示；主显示走上面的计时估算。
- 状态机跑在**后台线程**（只改字段，不碰 GDI+），UI 侧 `RefreshBatteryUi()` 只负责 `Render()` + 换 tooltip。

### 轮询策略（自适应 + 事件驱动）

不再是固定 8 秒：

| 状态 | 间隔 |
|---|---|
| 充电中 | **10 s**（要看充到多少） |
| 在线 | **60 s**（电量是慢变量，1%/几分钟级） |
| 休眠 / 关闭 / 无接收器 | **30 s** 重试 |

另外三处"立刻打断等待"的触发器：
1. `WM_DEVICECHANGE`（`BarForm.WndProc`）——插拔接收器、鼠标开关机；
2. `SystemEvents.PowerModeChanged == Resume`——系统唤醒；
3. 插拔接收器 / 开关机（`WM_DEVICECHANGE`）。

等待用 `ManualResetEventSlim.Wait(delay)` 实现，所以事件到来时是**立即**重读，不是等定时器。
首轮 0.5 s 就读一次，启动即出数。

> 关于耗电：一次查询是 20 字节 HID++ 报文，PC 侧开销可忽略；真正可能有成本的是"唤醒无线链路"。开源实现里 Kamio 在线时 1 s 一轮、GearPower 默认 30-60 s，说明**秒级不会把鼠标耗干**，但也没必要——电量百分比 60 s 粒度完全够，充电时再加密到 10 s。

### 已知限制 / 注意

- 每轮都重新枚举 SetupAPI（约几 ms），这是轮询的主要开销来源，不是 HID 读写本身。
- **充电时可能读不到**：G502 等设备插线后从接收器切到直连 USB，接收器仍枚举但不再应答。此时界面会进 `Sleeping`，靠 30 s 重试或插拔事件恢复。若后续要更稳，可在"读失败但接口还在"时缩短重试到 5 s。
- 电压曲线 `Curve` 是通用锂电近似（3300 mV → 0%，4200 mV → 100%），仅作 `0x1001` 兜底。
- G HUB / Options+ 独占设备时可能拿不到句柄，读不到按失联处理。
- `SwId = 0x0B`，多程序同时使用 HID++ 时可能互相抢应答。

### 开源项目参考（2026-12 查证，供以后扩展）

**Kamio-m/logi-batter-display**：在线 1 s / 离线 2 s 的定时器 + 鼠标活动节流（已连接 2 s、未找到 10 s）+ 插拔事件 6 次 250 ms burst + `PoweredOffAfterSeconds` 区分关机与休眠 + 充电速率平滑；插线切直连时每 5 s 重扫设备并保留旧记录。

**XAVIER0229/GearPower**：自动刷新 30 s / 60 s / 5 min / 关闭，注册表 + 本地缓存（30 天）；充电 / 休眠 / 低电量是三个独立视觉状态，托盘图标"未充电且最低电量优先"。

本项目的取舍：**没有鼠标活动检测**（我们的条常驻显示，且电量不需要那么实时），只保留状态机 + 自适应间隔 + 三个事件触发；视觉上把三个状态压进 30 px 的环里（闪电 / 虚线圈 / 淡显）。

## 10. 已知问题 / 待办

- [x] 充电 / 休眠 / 关闭 / 低电量 四态可视（闪电、虚线圈、淡显、红橙绿）
- [x] 自适应轮询（10 s / 60 s / 30 s）+ 插拔 / 唤醒 / 手动 三类事件触发
- [ ] 读失败但接口仍在时，把重试从 30 s 缩到 5 s（充电切直连场景）
- [ ] 鼠标活动检测（`WH_MOUSE_LL` 太重，可考虑 `GetLastInputInfo` 粗判）
- [x] 多屏不同 DPI / 运行中改缩放（`WM_DPICHANGED` → `Relayout()`）
- [x] 4K 缩放适配：`ui_scale` 配置项 + 设置面板「界面大小」。自动档完全跟随每块屏的系统 DPI（`DeviceDpi/96`），不做跨屏全局倍率——曾按最宽屏算出固定 1.73 倍，切到 1080p 副屏后仍套用导致两屏都偏大，已回退。4K 上想更大手动点选档位
- [ ] 设置面板无"关于/版本号"
- [ ] `lock_pos` 配置项未实现

---

## 11. 验证手段

改完 UI **必须截图确认**，不要靠脑补：

```powershell
# 会临时改写 config.ini（放到屏幕中部、关贴边），启动 exe、右键开面板、整窗截图，结束时还原
$env:SHOT_NAME = "SHOT_XXX.png"
powershell -NoProfile -ExecutionPolicy Bypass -File .\shot_settings.ps1
```

另有 `shot_bar.ps1`：只截悬浮条，配合环境变量 `SIM_EXE`（要截的 exe）、`FAKE_MODE`（charging / low / sleep / off / none，需配合一份注入了假读数的模拟构建）、`OUT_PNG` 使用；五种电量状态的验收图就是这样出的。

`shot_settings.ps1` 用 `EnumWindows` 按 PID 找窗口 + `CopyFromScreen` 截图（分层窗口截图必须走屏幕拷贝，`PrintWindow` 抓不到 `UpdateLayeredWindow` 的内容）。`test_*.ps1` 是历史调试脚本（点击命中、hover 展开等），可参考但别依赖。

想看像素级差异就用 Python 读 PNG 做剖面统计（本项目 UI 验收的常用手法：比较轨道色、胶囊宽高、白球直径、行 pitch）。
