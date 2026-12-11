# 系统雷达 v2

仿软媒系统雷达样式的桌面悬浮窗小工具，用 Python 重写，解决 Win11 下软媒雷达流量监控失效的问题，并加入实用增强功能。

## 功能

- **CPU 占用** — 实时百分比，点击数字可降低高占用非关键进程的优先级（白名单保护系统进程，安全可逆）
- **内存占用** — 实时百分比，点击数字调用 `EmptyWorkingSet` 释放闲置工作集
- **流量监控** — 上下行实时速度，自动选对物理网卡（规避虚拟网卡导致显示 0 的老问题），设置里可手动指定网卡
- **G502 电量** — HID++ 2.0 直读罗技接收器，无需 G HUB，热插拔检测，低电变红（G502 LIGHTSPEED 为电压估算值）

## 界面

- 紧凑小横条悬浮窗，仿软媒雷达原版布局
- 右键打开 iOS 风格设置面板：任务栏模式 / 置顶 / 锁定位置 / 贴边收起 / 5 种配色 / 透明度 / 显示项目 / 网卡选择
- 系统托盘：显示隐藏、立即读电量、退出

## 运行

直接双击 `系统雷达v2.exe`（单文件，无需安装运行库）。

源码运行：
```bash
pip install -r requirements.txt
python main.py
```

## G502 电量诊断

如果电量读不出来：
```bash
python logi_battery.py --probe
```
把输出发给开发者。注意：插好接收器、唤醒鼠标、退出 G HUB / Options+（它们会独占 HID 接口）。

## 编译

GitHub Actions 自动编译，见 `.github/workflows/build.yml`。本地：
```bash
pyinstaller --noconfirm --onefile --windowed --name "系统雷达v2" main.py
```

## 许可

MIT
