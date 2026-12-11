# -*- coding: utf-8 -*-
"""
sysops.py — 系统操作：网卡流量、CPU 降载、内存释放

CPU 降载策略（温和安全）：
  1. 找出 CPU 占用最高的一批进程
  2. 白名单保护（系统关键进程 / 驱动 / 当前程序自身）
  3. 把非白名单高占用进程的优先级降到 BELOW_NORMAL / IDLE（可逆，不强杀）
  4. 可选：结束用户明确指定的"垃圾进程"

内存释放：调用 EmptyWorkingSet + SetProcessWorkingSetSize，把闲置工作集换出，
          这是微软官方 API，安全但只是暂时性释放（系统需要时会自动换回）。
"""
import ctypes
import os
import time
from ctypes import wintypes

import psutil

# ---------- 白名单：这些进程绝不降载/结束 ----------
PROTECTED_NAMES = {
    "system", "system idle process", "registry", "smss.exe", "csrss.exe",
    "wininit.exe", "services.exe", "lsass.exe", "svchost.exe", "winlogon.exe",
    "dwm.exe", "explorer.exe", "fontdrvhost.exe", "sihost.exe", "ctfmon.exe",
    "taskhostw.exe", "runtimebroker.exe", "searchindexer.exe", "spoolsv.exe",
    "audiodg.exe", "conhost.exe", "winlogon.exe", "logonui.exe", "shellexperiencehost.exe",
    "startmenuexperiencehost.exe", "searchhost.exe", "textinputhost.exe",
    "applicationframehost.exe", "systemsettings.exe", "securityhealthservice.exe",
    "msmpeng.exe", "nissrv.exe", "smartheap.exe", "powershell.exe", "cmd.exe",
    "python.exe", "pythonw.exe", "radar.exe", "radar_ng.exe", "code.exe",
    "nvidia container", "nvdisplay.container.exe", "/amd/", "ati",
}

PROTECTED_PIDS = {0, 4}  # System Idle, System


def _is_protected(proc):
    try:
        if proc.pid in PROTECTED_PIDS or proc.pid == os.getpid():
            return True
        name = (proc.info.get("name") or "").lower()
        for p in PROTECTED_NAMES:
            if p in name:
                return True
        # 系统目录下的进程一律保护
        try:
            exe = proc.info.get("exe") or ""
            if exe.lower().startswith((r"c:\windows\system32", r"c:\windows\syswow64",
                                       r"c:\windows\winsxs")):
                return True
        except Exception:
            pass
        return False
    except (psutil.NoSuchProcess, psutil.AccessDenied):
        return True


# ---------- 网卡流量 ----------
class NetTraffic:
    """选一张网卡，统计实时上下行速度与累计流量。"""

    def __init__(self, nic_name=None):
        self.nic_name = nic_name
        self._last = None
        self._last_t = None
        self.total_sent = 0
        self.total_recv = 0

    def set_nic(self, name):
        self.nic_name = name
        self._last = None
        self._last_t = None

    @staticmethod
    def list_nics():
        """列出物理/虚拟网卡，供用户选择。"""
        stats = psutil.net_if_stats()
        addrs = psutil.net_if_addrs()
        result = []
        for name, st in stats.items():
            if not st.isup:
                continue
            # 排除明显的回环/虚拟适配器作为默认，但依然列出供选择
            result.append(name)
        return result

    def auto_pick(self):
        """自动挑一张"最像正在上网"的网卡：优先物理网卡且有流量。"""
        nics = self.list_nics()
        if not nics:
            return None
        counters = psutil.net_io_counters(pernic=True)
        virtual_keywords = ("virtual", "vmware", "vbox", "hyper-v", "wsl",
                            "loopback", "terraform", "tap", "vpn", "veth",
                            "蓝牙", "bluetooth")
        scored = []
        for name in nics:
            c = counters.get(name)
            if not c:
                continue
            score = 0
            low = name.lower()
            if not any(k in low for k in virtual_keywords):
                score += 10
            if c.bytes_sent + c.bytes_recv > 1024 * 1024:
                score += 5
            if st := psutil.net_if_stats().get(name):
                score += min(st.speed / 1000.0, 5)
            scored.append((score, name))
        scored.sort(reverse=True)
        return scored[0][1] if scored else nics[0]

    def sample(self):
        """返回 (down_Bps, up_Bps, total_sent, total_recv)。"""
        counters = psutil.net_io_counters(pernic=True)
        if self.nic_name is None or self.nic_name not in counters:
            picked = self.auto_pick()
            if picked:
                self.nic_name = picked
        c = counters.get(self.nic_name)
        if c is None:
            return 0.0, 0.0, self.total_sent, self.total_recv

        now = time.time()
        if self._last is not None and self._last_t:
            dt = now - self._last_t
            if dt > 0:
                down = max(0.0, (c.bytes_recv - self._last[0]) / dt)
                up = max(0.0, (c.bytes_sent - self._last[1]) / dt)
            else:
                down = up = 0.0
        else:
            down = up = 0.0
        self._last = (c.bytes_recv, c.bytes_sent)
        self._last_t = now
        return down, up, c.bytes_sent, c.bytes_recv


# ---------- CPU 降载 ----------
def cpu_lower(threshold=3.0, max_procs=6, aggressive=False):
    """
    降低高占用非关键进程的优先级。
    返回 (降载进程数, 释放的大致 CPU 百分点, 详情列表)。
    aggressive=True 时把优先级设为 IDLE，否则 BELOW_NORMAL。
    """
    try:
        procs = []
        for p in psutil.process_iter(["pid", "name", "exe"]):
            if _is_protected(p):
                continue
            try:
                p.cpu_percent(None)  # 初始化
                procs.append(p)
            except (psutil.NoSuchProcess, psutil.AccessDenied):
                pass
        time.sleep(0.35)  # 采样窗口
        scored = []
        for p in procs:
            try:
                cpu = p.cpu_percent(None)
                if cpu >= threshold:
                    scored.append((cpu, p))
            except (psutil.NoSuchProcess, psutil.AccessDenied):
                pass
        scored.sort(key=lambda x: x[0], reverse=True)

        new_prio = (psutil.IDLE_PRIORITY_CLASS if aggressive
                    else psutil.BELOW_NORMAL_PRIORITY_CLASS)
        changed = 0
        freed = 0.0
        details = []
        for cpu, p in scored[:max_procs]:
            try:
                old = p.nice()
                p.nice(new_prio)
                changed += 1
                freed += cpu
                details.append((p.pid, p.info.get("name", "?"), round(cpu, 1)))
            except (psutil.NoSuchProcess, psutil.AccessDenied):
                pass
        return changed, round(freed, 1), details
    except Exception:
        return 0, 0.0, []


def cpu_restore(below_normal_only=True):
    """把被降到 BELOW_NORMAL 的进程恢复到 NORMAL（尽力而为）。"""
    restored = 0
    for p in psutil.process_iter(["pid", "name"]):
        try:
            if p.nice() in (psutil.BELOW_NORMAL_PRIORITY_CLASS,
                            psutil.IDLE_PRIORITY_CLASS):
                if not _is_protected(p):
                    p.nice(psutil.NORMAL_PRIORITY_CLASS)
                    restored += 1
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            pass
    return restored


# ---------- 内存释放 ----------
def _empty_working_set(proc):
    """对单个进程调用 EmptyWorkingSet + SetProcessWorkingSetSize。"""
    PROCESS_SET_QUOTA = 0x0100
    PROCESS_QUERY_INFORMATION = 0x0400
    h = ctypes.windll.kernel32.OpenProcess(
        PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION, False, proc.pid)
    if not h:
        return 0
    freed = 0
    try:
        before = proc.memory_info().wset
        ctypes.windll.psapi.EmptyWorkingSet(h)
        ctypes.windll.kernel32.SetProcessWorkingSetSize(
            h, ctypes.c_size_t(-1), ctypes.c_size_t(-1))
        try:
            after = proc.memory_info().wset
            freed = max(0, before - after)
        except Exception:
            pass
    finally:
        ctypes.windll.kernel32.CloseHandle(h)
    return freed


def memory_release(min_wset_mb=8):
    """
    释放所有可访问进程的闲置工作集。
    返回 (释放进程数, 释放字节数)。
    """
    released_procs = 0
    total_freed = 0
    for p in psutil.process_iter(["pid", "name"]):
        try:
            if p.pid == os.getpid():
                continue
            wset = p.memory_info().wset
            if wset < min_wset_mb * 1024 * 1024:
                continue
            freed = _empty_working_set(p)
            if freed > 0:
                released_procs += 1
                total_freed += freed
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            pass
        except Exception:
            pass
    # 同时清理系统工作集（Standby list）——需要管理员，失败忽略
    try:
        ctypes.windll.kernel32.SetSystemFileCacheSize(
            ctypes.c_size_t(-1), ctypes.c_size_t(-1))
    except Exception:
        pass
    return released_procs, total_freed


def fmt_speed(bps):
    """字节/秒 -> 人类可读。"""
    if bps < 1024:
        return f"{bps:.0f} B/s"
    if bps < 1024 * 1024:
        return f"{bps/1024:.1f} K/S"
    return f"{bps/1024/1024:.2f} M/S"


def fmt_bytes(n):
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if n < 1024:
            return f"{n:.1f} {unit}"
        n /= 1024.0
    return f"{n:.1f} PB"
