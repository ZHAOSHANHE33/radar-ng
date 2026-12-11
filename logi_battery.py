# -*- coding: utf-8 -*-
"""
logi_battery.py — 罗技无线鼠标电量读取（HID++ 2.0）

参考开源项目：
  - Kamio-m/logi-batter-display (MIT)
  - XAVIER0229/GearPower (MIT)
  - Solaar 的 Logitech 电压换算曲线

不依赖 G HUB / Options+。直接向 Unifying / Lightspeed / Bolt 接收器发 HID++ 报文。
支持热插拔：每次读取都重新枚举 HID 总线。
"""
import hid

LOGITECH_VID = 0x046D
SOFTWARE_ID = 0x0B          # 避开 G HUB(0x0D) 与固件(0x0F)
REPORT_ID_LONG = 0x11
REPORT_ID_SHORT = 0x10

# 常见罗技接收器 PID
RECEIVER_PIDS = {
    0xC52B, 0xC532, 0xC539, 0xC540, 0xC548, 0xC526, 0xC531, 0xC533,
}
# 有线直连（插着 USB 线时鼠标自身）常见 PID（尽力而为）
WIRED_PIDS = {0xC08D, 0xC08F, 0xC081, 0xC07F, 0xC24A}

FEATURE_ROOT = 0x0000
FEATURE_BATTERY_STATUS = 0x1000
FEATURE_BATTERY_VOLTAGE = 0x1001
FEATURE_UNIFIED_BATTERY = 0x1004
FEATURE_DEVICE_NAME = 0x0005

# G502 LIGHTSPEED 电压->百分比估算曲线（按开源项目实测点校准：3773mV≈39%，3956mV≈75%）
_VOLTAGE_CURVE = [
    (3300, 0), (3400, 2), (3500, 6), (3600, 13), (3700, 25),
    (3773, 39), (3850, 52), (3900, 62), (3956, 75), (4000, 82),
    (4100, 93), (4200, 100),
]


def voltage_to_percent(mv):
    """把毫伏按插值曲线换算成百分比（估算值）。"""
    if mv <= _VOLTAGE_CURVE[0][0]:
        return 0
    if mv >= _VOLTAGE_CURVE[-1][0]:
        return 100
    for (v0, p0), (v1, p1) in zip(_VOLTAGE_CURVE, _VOLTAGE_CURVE[1:]):
        if v0 <= mv <= v1:
            return int(round(p0 + (p1 - p0) * (mv - v0) / (v1 - v0)))
    return 0


class BatteryResult:
    def __init__(self, percent=None, voltage=None, charging=None, name=None,
                 source=None, asleep=False):
        self.percent = percent
        self.voltage = voltage
        self.charging = charging
        self.name = name
        self.source = source
        self.asleep = asleep

    def __repr__(self):
        return (f"BatteryResult(percent={self.percent}, voltage={self.voltage}, "
                f"charging={self.charging}, name={self.name!r}, source={self.source!r}, "
                f"asleep={self.asleep})")


def _is_logitech_interface(dev):
    d = dev if isinstance(dev, dict) else dict(dev)
    if d.get("vendor_id", 0) != LOGITECH_VID:
        return False
    up = d.get("usage_page", 0)
    # 接收器的 HID++ 通道是厂商自定义页 0xFF00；也接受 0xFF01/0xFF03
    return up in (0xFF00, 0xFF01, 0xFF03) or d.get("interface_number") in (1, 2)


def _request(handle, dev_index, feature_index, func, params=b"", timeout=900):
    """发一条 HID++ 2.0 长报文并返回应答字节串。"""
    params = bytes(params)[:16].ljust(16, b"\x00")
    # HID++ 2.0: byte3 高 4 位是 function，低 4 位是 software id（原来写反）
    report = bytes([REPORT_ID_LONG, dev_index, feature_index,
                    (((func & 0x0F) << 4) | (SOFTWARE_ID & 0x0F)) & 0xFF]) + params
    try:
        handle.write(report)
        return handle.read(20, timeout_ms=timeout)
    except Exception:
        return None


def _feature_index(handle, dev_index, feature_id):
    """通过 Root(0x0000) 的 getFeature(function 0) 拿到特性索引。

    function 1 返回的是协议版本(4.2)，以前误当成索引，导致所有特性都被
    解析成索引 4。索引 0 表示设备不支持该特性。
    """
    params = bytes([(feature_id >> 8) & 0xFF, feature_id & 0xFF])
    r = _request(handle, dev_index, 0x00, 0, params)
    if r and len(r) >= 5 and r[2] != 0xFF and r[4] != 0:
        return r[4]
    return None


def _device_name(handle, dev_index):
    idx = _feature_index(handle, dev_index, FEATURE_DEVICE_NAME)
    if not idx:
        return None
    r = _request(handle, dev_index, idx, 1)
    if not r or len(r) < 6 or r[2] == 0xFF:
        return None
    raw = r[4:20]
    name = bytes(raw).split(b"\x00")[0]
    try:
        return name.decode("ascii", "ignore").strip() or None
    except Exception:
        return None


def _read_index(handle, dev_index):
    """尝试从某个 device index 读取电量，返回 BatteryResult 或 None。

    应答数据从 byte4 开始，状态字节在 byte6（byte5 是 coarse level）。
    状态值 1/2/4 = 充电中 / 接近充满 / 慢充。
    """
    def charging_by_status(st):
        return st in (1, 2, 4)

    # 优先 Unified Battery 0x1004（func 1 才是状态）
    idx = _feature_index(handle, dev_index, FEATURE_UNIFIED_BATTERY)
    if idx:
        r = _request(handle, dev_index, idx, 1)
        if r and len(r) >= 5:
            percent = r[4]
            status = r[6] if len(r) >= 7 else 0
            if percent == 0 and len(r) >= 6:
                percent = {1: 10, 2: 30, 4: 75, 8: 100}.get(r[5], 0)
            if 0 <= percent <= 100:
                return BatteryResult(percent=percent, charging=charging_by_status(status),
                                     name=_device_name(handle, dev_index),
                                     source="0x1004")

    # 其次 Battery Status 0x1000（func 0）
    idx = _feature_index(handle, dev_index, FEATURE_BATTERY_STATUS)
    if idx:
        r = _request(handle, dev_index, idx, 0)
        if r and len(r) >= 5:
            status = r[6] if len(r) >= 7 else 0
            percent = 100 if r[4] == 0 and status == 3 else r[4]
            if 0 <= percent <= 100:
                return BatteryResult(percent=percent, charging=charging_by_status(status),
                                     name=_device_name(handle, dev_index),
                                     source="0x1000")

    # 最后 Battery Voltage 0x1001（func 0，返回大端毫伏）—— G502 LIGHTSPEED 走这条
    idx = _feature_index(handle, dev_index, FEATURE_BATTERY_VOLTAGE)
    if idx:
        r = _request(handle, dev_index, idx, 0)
        if r and len(r) >= 7:
            mv = (r[4] << 8) | r[5]
            flags = r[6]
            if 2500 < mv < 5000:
                return BatteryResult(percent=voltage_to_percent(mv), voltage=mv,
                                     charging=(flags & 0x80) != 0 and (flags & 0x03) == 0,
                                     name=_device_name(handle, dev_index),
                                     source="0x1001(估算)")
    return None


def read_battery(name_contains=None):
    """
    读取一次罗技鼠标电量。返回 BatteryResult；读不到返回 None。
    每次调用都重新枚举 HID，天然支持热插拔。
    默认不过滤名称：任何支持 HID++ 电池特性的罗技鼠标都可读。
    """
    try:
        devices = hid.enumerate()
    except Exception:
        return None

    candidates = [d for d in devices if _is_logitech_interface(d)]
    if not candidates:
        return None

    handle = None
    try:
        for d in candidates:
            pid = d.get("product_id", 0)
            try:
                handle = hid.device()
                # 必须按 path 打开：同一个接收器有多个 HID 集合，open(vid,pid)
                # 只会命中第一个（标准鼠标集合），HID++ 报文发到那里没有应答。
                handle.open_path(d["path"])
            except Exception:
                handle = None
                continue

            # 接收器：尝试 device index 1..6；有线直连：0x00 / 0xFF
            indexes = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06]
            if pid in WIRED_PIDS or (pid not in RECEIVER_PIDS and
                                     d.get("usage_page") not in (0xFF00,)):
                indexes = [0x00, 0xFF, 0x01]

            for di in indexes:
                res = _read_index(handle, di)
                if res is None:
                    continue
                if name_contains and res.name:
                    if name_contains.lower() not in res.name.lower():
                        continue
                return res
    finally:
        if handle is not None:
            try:
                handle.close()
            except Exception:
                pass
    return None


def probe():
    """诊断：打印 HID 总线上的罗技设备及各 index 的探测结果。"""
    print("=== LogiBattery probe ===")
    try:
        devices = hid.enumerate()
    except Exception as e:
        print("hid.enumerate failed:", e)
        return
    logi = [d for d in devices if d.get("vendor_id", 0) == LOGITECH_VID]
    print(f"Logitech HID interfaces: {len(logi)}")
    for i, d in enumerate(logi):
        print(f"[{i}] VID={d.get('vendor_id'):04X} PID={d.get('product_id'):04X} "
              f"usage={d.get('usage_page',0):04X}/{d.get('usage',0):04X} "
              f"iface={d.get('interface_number')} "
              f"name={d.get('product_string','')!r}")
    for d in logi:
        if not _is_logitech_interface(d):
            continue
        print(f"\n-- probing PID {d.get('product_id'):04X} --")
        h = None
        try:
            h = hid.device()
            h.open_path(d["path"])
            for di in [0x01, 0x02, 0x03, 0x00, 0xFF]:
                name = _device_name(h, di)
                res = _read_index(h, di)
                if name or res:
                    print(f"  index 0x{di:02X}: name={name!r} battery={res}")
        except Exception as e:
            print(f"  open failed: {e}")
        finally:
            if h:
                try:
                    h.close()
                except Exception:
                    pass
    print("\nIf nothing found: unplug/replug receiver, wake the mouse, "
          "and quit G HUB/Options+ (they may grab the interface).")


if __name__ == "__main__":
    import sys
    if "--probe" in sys.argv:
        probe()
    else:
        r = read_battery()
        print(r if r else "No Logitech mouse battery detected.")
