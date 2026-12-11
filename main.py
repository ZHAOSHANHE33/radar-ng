# -*- coding: utf-8 -*-
"""
系统雷达 v2 — 仿软媒雷达样式 + 增强功能
悬浮窗：CPU / 内存 / 流量 / G502 电量 + 点击降载/释放

依赖：PySide6, psutil, hidapi
"""
import os
import sys
import json

from PySide6 import QtCore, QtGui, QtWidgets
from PySide6.QtCore import Qt, QTimer, Signal, QObject
from PySide6.QtGui import QCursor
from PySide6.QtWidgets import (QApplication, QWidget, QFrame, QLabel, QVBoxLayout,
                               QHBoxLayout, QCheckBox, QSlider, QComboBox,
                               QPushButton, QMenu, QSystemTrayIcon)

import psutil
import sysops
import logi_battery

APP_DIR = os.path.dirname(os.path.abspath(__file__))
CFG_PATH = os.path.join(APP_DIR, "config.json")

# 浮窗样式配色（仿软媒雷达的 5 种预设）
THEMES = [
    {"name": "蓝", "bg": "#2f9be0"},
    {"name": "黑", "bg": "#222222"},
    {"name": "粉", "bg": "#e96aa8"},
    {"name": "青", "bg": "#4ec9c9"},
    {"name": "橙", "bg": "#f5a623"},
]

DEFAULT_CFG = {
    "theme": 0, "opacity": 85, "always_on_top": True, "lock_pos": False,
    "edge_collapse": True, "taskbar_mode": False, "show_cpu": True,
    "show_mem": True, "show_net": True, "show_g502": True, "nic": None,
    "refresh_ms": 1000,
}


def load_cfg():
    cfg = dict(DEFAULT_CFG)
    try:
        if os.path.exists(CFG_PATH):
            with open(CFG_PATH, "r", encoding="utf-8") as f:
                cfg.update(json.load(f))
    except Exception:
        pass
    return cfg


def save_cfg(cfg):
    try:
        with open(CFG_PATH, "w", encoding="utf-8") as f:
            json.dump(cfg, f, ensure_ascii=False, indent=2)
    except Exception:
        pass


class BatteryWorker(QObject):
    result = Signal(object)

    def __init__(self):
        super().__init__()
        self._running = True

    def run(self):
        while self._running:
            try:
                self.result.emit(logi_battery.read_battery())
            except Exception:
                self.result.emit(None)
            QtCore.QThread.msleep(8000)

    def stop(self):
        self._running = False


class RadarWindow(QWidget):
    def __init__(self):
        super().__init__()
        self.cfg = load_cfg()
        self._drag_pos = None
        self._collapsed = False
        self._expanded_geom = None
        self._dlg = None
        self.net = sysops.NetTraffic(self.cfg.get("nic"))
        self._build_ui()
        self._apply_cfg()
        self._start_timers()

    # ---------- UI ----------
    def _build_ui(self):
        self.setWindowFlags(Qt.FramelessWindowHint | Qt.Tool)
        self.setAttribute(Qt.WA_TranslucentBackground, True)

        root = QVBoxLayout(self)
        root.setContentsMargins(0, 0, 0, 0)
        root.setSpacing(0)

        self.card = QFrame()
        self.card.setObjectName("card")
        card_layout = QVBoxLayout(self.card)
        card_layout.setContentsMargins(7, 5, 7, 5)
        card_layout.setSpacing(2)

        self.lbl_cpu_tag = QLabel("CPU")
        self.lbl_cpu_tag.setObjectName("tag")
        self.lbl_cpu = QLabel("--%")
        self.lbl_cpu.setObjectName("val")
        self.lbl_mem_tag = QLabel("内存")
        self.lbl_mem_tag.setObjectName("tag")
        self.lbl_mem = QLabel("--%")
        self.lbl_mem.setObjectName("val")
        self.lbl_net = QLabel("↑ --\n↓ --")
        self.lbl_net.setObjectName("net")
        self.lbl_battery = QLabel("G502 --")
        self.lbl_battery.setObjectName("battery")

        tags = QHBoxLayout(); tags.setSpacing(4)
        tags.addWidget(self.lbl_cpu_tag); tags.addWidget(self.lbl_mem_tag)
        vals = QHBoxLayout(); vals.setSpacing(6)
        vals.addWidget(self.lbl_cpu); vals.addWidget(self.lbl_mem)
        block = QVBoxLayout(); block.setSpacing(1)
        block.addLayout(tags); block.addLayout(vals)

        top = QHBoxLayout(); top.setSpacing(6)
        top.addLayout(block); top.addStretch(1)
        self.lbl_net.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
        top.addWidget(self.lbl_net)
        card_layout.addLayout(top)
        card_layout.addWidget(self.lbl_battery)
        root.addWidget(self.card)

        for lbl in (self.lbl_cpu, self.lbl_mem):
            lbl.setCursor(QCursor(Qt.PointingHandCursor))
        self.lbl_cpu.mousePressEvent = lambda e: self.on_cpu_click()
        self.lbl_mem.mousePressEvent = lambda e: self.on_mem_click()

        self.tray = QSystemTrayIcon(self)
        self.tray.setToolTip("系统雷达 v2")
        m = QMenu()
        m.addAction("显示/隐藏", self.toggle_visible)
        m.addAction("立即读电量", self.force_battery)
        m.addSeparator()
        m.addAction("退出", self.quit_app)
        self.tray.setContextMenu(m)
        self.tray.show()

    def _apply_cfg(self):
        t = THEMES[self.cfg["theme"] % len(THEMES)]
        self.setWindowOpacity(self.cfg["opacity"] / 100.0)
        self.card.setStyleSheet(f"""
            QFrame#card {{
                background:#f5f5f7; border:1px solid #d5d5da; border-radius:4px;
            }}
            QLabel#tag {{
                background:{t['bg']}; color:#fff; border-radius:2px;
                font:10px 'Microsoft YaHei'; padding:1px 5px;
            }}
            QLabel#val {{ color:{t['bg']}; font:15px 'Microsoft YaHei'; }}
            QLabel#net {{ color:#444; font:12px 'Microsoft YaHei'; }}
            QLabel#battery {{ color:#666; font:11px 'Microsoft YaHei'; }}
        """)
        self.lbl_cpu_tag.setVisible(self.cfg["show_cpu"])
        self.lbl_cpu.setVisible(self.cfg["show_cpu"])
        self.lbl_mem_tag.setVisible(self.cfg["show_mem"])
        self.lbl_mem.setVisible(self.cfg["show_mem"])
        self.lbl_net.setVisible(self.cfg["show_net"] and not self._collapsed)
        self.lbl_battery.setVisible(self.cfg["show_g502"] and not self._collapsed)
        self.adjustSize()

    def _start_timers(self):
        self.refresh_timer = QTimer(self)
        self.refresh_timer.timeout.connect(self.refresh)
        self.refresh_timer.start(self.cfg.get("refresh_ms", 1000))
        self.refresh()

        self.bat_thread = QtCore.QThread(self)
        self.battery_worker = BatteryWorker()
        self.battery_worker.moveToThread(self.bat_thread)
        self.bat_thread.started.connect(self.battery_worker.run)
        self.battery_worker.result.connect(self.on_battery)
        self.bat_thread.start()

    # ---------- 数据刷新 ----------
    def refresh(self):
        cpu = psutil.cpu_percent(None)
        mem = psutil.virtual_memory()
        self.lbl_cpu.setText(f"{cpu:.0f}%")
        self.lbl_mem.setText(f"{mem.percent:.0f}%")
        down, up, sent, recv = self.net.sample()
        self.lbl_net.setText(f"↑ {sysops.fmt_speed(up)}\n↓ {sysops.fmt_speed(down)}")
        self.lbl_net.setToolTip(
            f"网卡: {self.net.nic_name or '自动'}\n"
            f"累计上传: {sysops.fmt_bytes(sent)}\n累计下载: {sysops.fmt_bytes(recv)}")

    def on_battery(self, r):
        self._battery = r
        if not self.cfg["show_g502"]:
            return
        if r is None:
            self.lbl_battery.setText("G502 未检测到（插入接收器/唤醒鼠标）")
            return
        if r.percent is None:
            self.lbl_battery.setText("G502 --")
            return
        tag = " (估算)" if "估算" in (r.source or "") else ""
        charge = " ⚡充电中" if r.charging else ""
        name = r.name or "G502"
        color = "#e74c3c" if r.percent <= 20 else "#27ae60"
        self.lbl_battery.setText(f"{name} {r.percent}%{tag}{charge}")
        self.lbl_battery.setStyleSheet(
            f"color:{color}; font:11px 'Microsoft YaHei';")

    # ---------- 点击操作 ----------
    def on_cpu_click(self):
        changed, freed, details = sysops.cpu_lower()
        self.lbl_cpu.setText(f"-{int(freed)}%")
        self.lbl_cpu.setToolTip(
            f"已降低 {changed} 个高占用进程的优先级\n"
            + "\n".join(f"{n} {c}%" for _, n, c in details))
        QtCore.QTimer.singleShot(1200, self.refresh)

    def on_mem_click(self):
        procs, freed = sysops.memory_release()
        self.lbl_mem.setText(f"+{int(freed/1024/1024)}M")
        self.lbl_mem.setToolTip(
            f"已清理 {procs} 个进程工作集，释放约 {sysops.fmt_bytes(freed)}\n"
            "（系统需要时会自动换回，属正常现象）")
        QtCore.QTimer.singleShot(1200, self.refresh)

    def force_battery(self):
        self.battery_worker.result.emit(logi_battery.read_battery())

    # ---------- 拖动 / 贴边 ----------
    def mousePressEvent(self, e):
        if not self.cfg["lock_pos"] and e.button() == Qt.LeftButton:
            self._drag_pos = e.globalPosition().toPoint() - self.frameGeometry().topLeft()

    def mouseMoveEvent(self, e):
        if self._drag_pos is not None and not self.cfg["lock_pos"]:
            self.move(e.globalPosition().toPoint() - self._drag_pos)

    def mouseReleaseEvent(self, e):
        self._drag_pos = None
        if self.cfg["edge_collapse"]:
            self._maybe_collapse()

    def _maybe_collapse(self):
        g = self.geometry()
        scr = QApplication.primaryScreen().availableGeometry()
        near = (g.left() <= scr.left() + 12 or g.right() >= scr.right() - 12
                or g.top() <= scr.top() + 12)
        if near and not self._collapsed:
            self._expanded_geom = g
            self._collapsed = True
            self.lbl_net.hide(); self.lbl_battery.hide()
            self.adjustSize()
        elif not near and self._collapsed:
            self._collapsed = False
            self.lbl_net.show()
            self.lbl_battery.setVisible(self.cfg["show_g502"])
            if self._expanded_geom:
                self.setGeometry(self._expanded_geom)
            self.adjustSize()

    # ---------- 设置面板 ----------
    def contextMenuEvent(self, e):
        self.show_settings(e.globalPos())

    def show_settings(self, pos):
        self._dlg = SettingsDialog(self.cfg, self.net)
        self._dlg.cfg_saved.connect(self.on_cfg_saved)
        self._dlg.show()
        self._dlg.move(pos)

    def on_cfg_saved(self, cfg):
        self.cfg = cfg
        save_cfg(cfg)
        flags = Qt.FramelessWindowHint | Qt.Tool
        if cfg["always_on_top"]:
            flags |= Qt.WindowStaysOnTopHint
        self.setWindowFlags(flags)
        self.show()
        self.raise_()
        self._apply_cfg()
        self.net.set_nic(cfg.get("nic"))
        self.refresh_timer.setInterval(cfg.get("refresh_ms", 1000))

    def toggle_visible(self):
        self.hide() if self.isVisible() else (self.show(), self.raise_())

    def quit_app(self):
        self.battery_worker.stop()
        self.bat_thread.quit()
        self.bat_thread.wait(2000)
        self.tray.hide()
        QApplication.quit()


class SettingsDialog(QWidget):
    cfg_saved = Signal(dict)

    def __init__(self, cfg, net):
        super().__init__()
        self.cfg = dict(cfg)
        self.net = net
        self.setWindowFlags(Qt.Popup | Qt.FramelessWindowHint)
        self.setAttribute(Qt.WA_TranslucentBackground, True)
        self.setFixedWidth(240)
        self._build()

    def _build(self):
        outer = QVBoxLayout(self)
        outer.setContentsMargins(0, 0, 0, 0)
        self.panel = QFrame()
        self.panel.setObjectName("panel")
        self.panel.setStyleSheet("""
            QFrame#panel { background:#fff; border:1px solid #d5d5da; border-radius:8px; }
            QLabel { color:#333; font:13px 'Microsoft YaHei'; }
            QCheckBox { color:#333; font:12px 'Microsoft YaHei'; }
        """)
        lay = QVBoxLayout(self.panel)
        lay.setContentsMargins(12, 6, 12, 10)
        lay.setSpacing(0)

        def add_toggle(text, key, default=True):
            row = QHBoxLayout(); row.setSpacing(4)
            row.addWidget(QLabel(text)); row.addStretch(1)
            cb = QCheckBox()
            cb.setChecked(bool(self.cfg.get(key, default)))
            cb.setStyleSheet(TOGGLE_STYLE)
            cb.stateChanged.connect(lambda s, k=key: self.cfg.__setitem__(k, bool(s)))
            row.addWidget(cb)
            lay.addLayout(row); lay.addWidget(HLine())

        add_toggle("在任务栏显示", "taskbar_mode", False)
        add_toggle("始终置顶显示", "always_on_top", True)
        add_toggle("锁定悬浮窗位置", "lock_pos", False)
        add_toggle("贴边时收起", "edge_collapse", True)

        # 浮窗样式色块
        row = QHBoxLayout()
        row.addWidget(QLabel("浮窗样式")); row.addStretch(1)
        self.theme_btns = []
        for i, t in enumerate(THEMES):
            b = QPushButton(); b.setFixedSize(18, 18)
            b.setStyleSheet(f"background:{t['bg']};border:{'2px solid #666' if i == self.cfg['theme'] else 'none'};border-radius:2px;")
            b.clicked.connect(lambda _, idx=i: self._set_theme(idx))
            self.theme_btns.append(b); row.addWidget(b)
        lay.addLayout(row); lay.addWidget(HLine())

        # 网卡
        row = QHBoxLayout()
        row.addWidget(QLabel("流量网卡")); row.addStretch(1)
        self.nic_combo = QComboBox(); self.nic_combo.setFixedWidth(120)
        self.nic_combo.addItem("自动选择", None)
        for n in sysops.NetTraffic.list_nics():
            self.nic_combo.addItem(n, n)
        idx = self.nic_combo.findData(self.cfg.get("nic"))
        self.nic_combo.setCurrentIndex(max(idx, 0))
        self.nic_combo.currentIndexChanged.connect(
            lambda: self.cfg.__setitem__("nic", self.nic_combo.currentData()))
        row.addWidget(self.nic_combo)
        lay.addLayout(row); lay.addWidget(HLine())

        # 透明度
        col = QVBoxLayout(); col.setSpacing(2)
        col.addWidget(QLabel("透明度调节"))
        sl = QSlider(Qt.Horizontal); sl.setRange(20, 100)
        sl.setValue(self.cfg.get("opacity", 85))
        sl.valueChanged.connect(lambda v: self.cfg.__setitem__("opacity", v))
        col.addWidget(sl)
        lay.addLayout(col); lay.addWidget(HLine())

        # 显示项目
        title = QLabel("显示项目")
        title.setStyleSheet("color:#2f9be0; font:12px 'Microsoft YaHei';")
        lay.addWidget(title)
        grid = QHBoxLayout(); grid.setSpacing(8)
        left, right = QVBoxLayout(), QVBoxLayout()
        for text, key, target in [
            ("CPU使用率", "show_cpu", left), ("内存使用率", "show_mem", right),
            ("流量监控", "show_net", left), ("G502电量", "show_g502", right),
        ]:
            cb = QCheckBox(text)
            cb.setChecked(bool(self.cfg.get(key, True)))
            cb.stateChanged.connect(lambda s, k=key: self.cfg.__setitem__(k, bool(s)))
            target.addWidget(cb)
        grid.addLayout(left); grid.addLayout(right)
        lay.addLayout(grid); lay.addSpacing(6)

        btn = QPushButton("关闭")
        btn.clicked.connect(self._save)
        lay.addWidget(btn)
        outer.addWidget(self.panel)

    def _set_theme(self, idx):
        self.cfg["theme"] = idx
        for i, b in enumerate(self.theme_btns):
            b.setStyleSheet(
                f"background:{THEMES[i]['bg']};"
                f"border:{'2px solid #666' if i == idx else 'none'};border-radius:2px;")

    def _save(self):
        self.cfg_saved.emit(self.cfg)
        self.close()


TOGGLE_STYLE = """
QCheckBox::indicator {
    width:34px; height:18px; border-radius:9px;
    background:#d8d8dd; border:none;
}
QCheckBox::indicator:checked { background:#3b82f6; }
"""


class HLine(QFrame):
    def __init__(self):
        super().__init__()
        self.setFrameShape(QFrame.HLine)
        self.setStyleSheet("color:#ececec; max-height:1px;")


def main():
    app = QApplication(sys.argv)
    app.setQuitOnLastWindowClosed(False)
    w = RadarWindow()
    w.show()
    sys.exit(app.exec())


if __name__ == "__main__":
    main()
