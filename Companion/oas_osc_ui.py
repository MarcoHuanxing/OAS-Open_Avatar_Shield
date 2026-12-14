#!/usr/bin/env python3
"""
OpenAvatarShield 1.0 — VRChat OSC Local Key Unlock Companion UI (MIT License)

UI Tiers (--ui {auto,ctk,web,tk}):
  1. ctk (Preferred on Windows/Desktop): Modern rounded sidebar desktop GUI built with customtkinter.
  2. web (Zero-install fallback / --web / headless): Sleek glassmorphic localhost SPA dashboard
     (opens as a frameless Edge/Chrome --app window on Windows when available).
  3. tk  (Legacy fallback --ui tk): Pure stdlib dark tkinter/ttk desktop window.
"""

from __future__ import annotations

import argparse
import json
import os
import secrets
import shutil
import subprocess
import sys
import threading
import webbrowser
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
APP_DIR = Path(sys.executable).resolve().parent if getattr(sys, "frozen", False) else SCRIPT_DIR
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import oas_osc_companion as osc  # noqa: E402


def resolve_default_vault_path() -> str:
    """Locate OpenAvatarShieldVault directory cleanly both from source and PyInstaller EXE."""
    candidates = [
        Path.cwd() / "OpenAvatarShieldVault",
        APP_DIR / "OpenAvatarShieldVault",
        APP_DIR.parent / "OpenAvatarShieldVault",
        APP_DIR.parent.parent / "OpenAvatarShieldVault",
    ]
    for cand in candidates:
        if cand.is_dir():
            return str(cand)
    return str(APP_DIR / "OpenAvatarShieldVault")


def resolve_default_friends_path(vault_path: str) -> str:
    p = Path(vault_path).resolve()
    base_dir = p.parent if p.name.lower().endswith(".json") else p
    return str(base_dir / "friends.oas.json")


# ---------------------------------------------------------------------------
# UI-Agnostic Controller (Shared by customtkinter GUI, Web SPA & tkinter Fallback)
# ---------------------------------------------------------------------------
class CompanionController:
    def __init__(
        self,
        *,
        vault_path: str = "OpenAvatarShieldVault",
        friends_path: str = "OpenAvatarShieldVault/friends.oas.json",
        listen_port: int = 9001,
        send_port: int = 9000,
        refresh_interval: float = 3.0,
        progress_duration: float = 0.45,
        vrc_log_dir: str | None = None,
    ) -> None:
        self.vault_path = str(vault_path)
        self.listen_port = int(listen_port)
        self.send_port = int(send_port)
        self.refresh_interval = float(refresh_interval)
        self.progress_duration = float(progress_duration)
        self.friend_only_auto_lock = False

        self.friends = osc.FriendRegistry(friends_path)
        self.watcher = osc.VrcLogRoomWatcher(self.friends, log_dir=vrc_log_dir)
        self.keys: dict[str, dict[str, Any]] = {}
        self.daemon: osc.OscCompanionDaemon | None = None
        self.bound_listen_port: int | None = None
        self._lock = threading.Lock()

    def create_demo_entry(
        self,
        vault_path: str,
        passphrase: str,
        blueprint_id: str,
        param_prefix: str = "OAS_K_",
        iterations: int = osc.PBKDF2_ITERATIONS,
        sync_mode: str = "sync64",
        avtr_salted: bool = False,
    ) -> dict[str, Any]:
        limbs = [secrets.randbelow(128) for _ in range(8)]
        if not any(limbs):
            limbs[0] = 1
        out = osc.save_vault_entry(
            vault_path, passphrase, blueprint_id, limbs, param_prefix,
            iterations=iterations, sync_mode=sync_mode, avtr_salted=avtr_salted,
        )
        self.vault_path = str(out)
        return {
            "ok": True,
            "vault_path": str(out),
            "blueprint_id": blueprint_id,
            "param_prefix": param_prefix,
            "sync_mode": sync_mode,
            "avtr_salted": avtr_salted,
        }

    def unlock_vault(self, vault_path: str, passphrase: str) -> dict[str, Any]:
        clean_path = str(vault_path).strip().strip('"').strip("'")
        loaded, failed_bps = osc.load_decrypted_vault_detailed(clean_path, passphrase)
        with self._lock:
            self.vault_path = clean_path
            self.keys = loaded
            d = self.daemon
            if d is not None:
                d.keys_by_blueprint = loaded
        if d is not None:
            d.try_auto_detect_current_avatar()
        return {
            "ok": True,
            "blueprints": sorted(loaded.keys()),
            "count": len(loaded),
            "skipped": failed_bps,
        }

    def start_osc(
        self,
        listen_port: int | None = None,
        send_port: int | None = None,
        refresh_interval: float | None = None,
    ) -> dict[str, Any]:
        with self._lock:
            if listen_port is not None:
                self.listen_port = int(listen_port)
            if send_port is not None:
                self.send_port = int(send_port)
            if refresh_interval is not None:
                self.refresh_interval = float(refresh_interval)

            if self.daemon is not None:
                self.daemon.stop()

            self.daemon = osc.OscCompanionDaemon(
                self.keys,
                listen_port=self.listen_port,
                send_port=self.send_port,
                refresh_interval=self.refresh_interval,
                progress_duration=self.progress_duration,
                friend_only_auto_lock=self.friend_only_auto_lock,
                room_watcher=self.watcher,
                verbose=False,
            )
            self.bound_listen_port = self.daemon.start()
        return {"ok": True, "listen_port": self.bound_listen_port, "send_port": self.send_port}

    def stop_osc(self) -> dict[str, Any]:
        with self._lock:
            if self.daemon is not None:
                self.daemon.stop()
                self.daemon = None
                self.bound_listen_port = None
        return {"ok": True}

    def manual_unlock(self, blueprint_id: str) -> dict[str, Any]:
        with self._lock:
            d = self.daemon
        if d is None:
            raise RuntimeError("OSC 服务尚未启动，请先点击「启动 OSC 服务」。")
        ok = d.unlock_blueprint(blueprint_id.strip(), bypass_friend_guard=False)
        return {"ok": ok, "unlocked": d.is_unlocked, "progress": d.current_progress}

    def manual_lock(self) -> dict[str, Any]:
        with self._lock:
            d = self.daemon
        if d is None:
            return {"ok": True, "unlocked": False, "progress": 0.0}
        d.lock_current(reason="manual UI lock")
        return {"ok": True, "unlocked": False, "progress": 0.0}

    def update_room_settings(
        self,
        *,
        friend_only_auto_lock: bool | None = None,
        vrc_log_dir: str | None = None,
    ) -> dict[str, Any]:
        with self._lock:
            if friend_only_auto_lock is not None:
                self.friend_only_auto_lock = bool(friend_only_auto_lock)
                if self.daemon is not None:
                    self.daemon.friend_only_auto_lock = self.friend_only_auto_lock
                    self.daemon.evaluate_room_policy()
            if vrc_log_dir is not None and vrc_log_dir.strip():
                self.watcher.log_dir = Path(vrc_log_dir.strip())
        return {
            "ok": True,
            "friend_only_auto_lock": self.friend_only_auto_lock,
            "vrc_log_dir": str(self.watcher.log_dir or ""),
        }

    def get_status(self) -> dict[str, Any]:
        with self._lock:
            d = self.daemon
            running = d is not None
            return {
                "running": running,
                "vault_path": self.vault_path,
                "blueprints": sorted(self.keys.keys()),
                "blueprint_meta": {
                    bp: {
                        "sync_mode": info.get("sync_mode", "sync64"),
                        "avtr_salted": bool(info.get("avtr_salted", False)),
                        "source_file": info.get("source_file", ""),
                    }
                    for bp, info in self.keys.items()
                },
                "listen_port": self.bound_listen_port if running else self.listen_port,
                "send_port": self.send_port,
                "refresh_interval": self.refresh_interval,
                "active_blueprint": d.active_blueprint if d else None,
                "active_prefix": d.active_prefix if d else None,
                "active_sync_mode": d.active_sync_mode if d else "sync64",
                "active_avtr_salted": d.active_avtr_salted if d else False,
                "is_unlocked": d.is_unlocked if d else False,
                "progress": d.current_progress if d else 0.0,
                "locked_by_friend_guard": d.locked_by_friend_guard if d else False,
                "friend_only_auto_lock": self.friend_only_auto_lock,
                "vrc_log_dir": str(self.watcher.log_dir or ""),
                "current_world": self.watcher.current_world,
                "room_players": self.watcher.snapshot_players(),
                "friends": self.friends.snapshot(),
                "logs": list(d.event_logs) if d else [],
            }


# ---------------------------------------------------------------------------
# Tier 1 (Preferred Native Desktop): Modern customtkinter Sidebar GUI
# ---------------------------------------------------------------------------
def run_ctk_gui(controller: CompanionController) -> None:
    if sys.platform == "win32":
        try:
            import ctypes
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            pass

    import customtkinter as ctk
    from tkinter import filedialog, messagebox

    ctk.set_appearance_mode("dark")
    ctk.set_default_color_theme("blue")

    FONT = "Microsoft YaHei UI" if sys.platform == "win32" else "Sans"

    app = ctk.CTk()
    app.title("OpenAvatarShield 1.0 — VRChat OSC 本地密钥解锁助手")
    app.geometry("1020x680")
    app.minsize(880, 600)

    app.grid_columnconfigure(1, weight=1)
    app.grid_rowconfigure(0, weight=1)

    # ---- Left Sidebar ----
    sidebar = ctk.CTkFrame(app, width=220, corner_radius=0, fg_color=("#e2e8f0", "#0b1220"))
    sidebar.grid(row=0, column=0, sticky="nsew")
    sidebar.grid_rowconfigure(5, weight=1)

    ctk.CTkLabel(
        sidebar,
        text="OpenAvatarShield",
        font=ctk.CTkFont(family=FONT, size=18, weight="bold"),
        text_color=("#0284c7", "#38bdf8"),
    ).grid(row=0, column=0, padx=20, pady=(24, 2), sticky="w")
    ctk.CTkLabel(
        sidebar,
        text="v1.0.3 · OSC 本地密钥解锁助手",
        font=ctk.CTkFont(family=FONT, size=11),
        text_color=("#475569", "#94a3b8"),
    ).grid(row=1, column=0, padx=20, pady=(0, 14), sticky="w")

    status_badge = ctk.CTkLabel(
        sidebar,
        text="● OSC 未启动",
        corner_radius=12,
        fg_color=("#cbd5e1", "#1e293b"),
        text_color=("#334155", "#94a3b8"),
        font=ctk.CTkFont(family=FONT, size=12, weight="bold"),
        padx=12,
        pady=6,
    )
    status_badge.grid(row=2, column=0, padx=18, pady=(0, 18), sticky="ew")

    nav_buttons: dict[str, ctk.CTkButton] = {}
    views: dict[str, ctk.CTkFrame] = {}

    def select_view(key: str) -> None:
        for k, frame in views.items():
            if k == key:
                frame.grid(row=0, column=1, sticky="nsew", padx=20, pady=20)
                nav_buttons[k].configure(fg_color=("#0284c7", "#1e3a5f"), text_color=("#ffffff", "#38bdf8"))
            else:
                frame.grid_forget()
                nav_buttons[k].configure(fg_color="transparent", text_color=("#334155", "#cbd5e1"))

    nav_items = [
        ("main", "主控台 · 密钥与解锁", 3),
        ("friends", "好友守卫 (isFriend)", 4),
    ]
    for key, label, row_idx in nav_items:
        btn = ctk.CTkButton(
            sidebar,
            text=label,
            anchor="w",
            height=40,
            corner_radius=10,
            fg_color="transparent",
            hover_color=("#cbd5e1", "#1e293b"),
            font=ctk.CTkFont(family=FONT, size=13, weight="bold"),
            command=lambda k=key: select_view(k),
        )
        btn.grid(row=row_idx, column=0, padx=14, pady=4, sticky="ew")
        nav_buttons[key] = btn

    btn_logs = ctk.CTkButton(
        sidebar,
        text="OSC 端口与实时日志",
        anchor="w",
        height=40,
        corner_radius=10,
        fg_color="transparent",
        hover_color=("#cbd5e1", "#1e293b"),
        font=ctk.CTkFont(family=FONT, size=13, weight="bold"),
        command=lambda: select_view("osc"),
    )
    btn_logs.grid(row=5, column=0, padx=14, pady=4, sticky="new")
    nav_buttons["osc"] = btn_logs

    # Sidebar bottom controls
    quick_osc_btn = ctk.CTkButton(
        sidebar,
        text="启动 OSC 服务",
        height=38,
        corner_radius=10,
        fg_color="#0ea5e9",
        hover_color="#0284c7",
        font=ctk.CTkFont(family=FONT, size=13, weight="bold"),
    )
    quick_osc_btn.grid(row=6, column=0, padx=16, pady=(8, 8), sticky="ew")

    theme_menu = ctk.CTkOptionMenu(
        sidebar,
        values=["深色模式", "浅色模式", "跟随系统"],
        command=lambda v: ctk.set_appearance_mode({"深色模式": "dark", "浅色模式": "light", "跟随系统": "system"}[v]),
        height=32,
        corner_radius=8,
        font=ctk.CTkFont(family=FONT, size=12),
    )
    theme_menu.set("深色模式")
    theme_menu.grid(row=7, column=0, padx=16, pady=(0, 18), sticky="ew")

    # ---- View 1: Main Console & Vault ----
    v_main = ctk.CTkFrame(app, fg_color="transparent")
    v_main.grid_columnconfigure(0, weight=1)
    views["main"] = v_main

    # Metrics Strip
    metrics = ctk.CTkFrame(v_main, fg_color="transparent")
    metrics.grid(row=0, column=0, sticky="ew", pady=(0, 14))
    metrics.grid_columnconfigure((0, 1, 2), weight=1)

    def _metric_card(parent: Any, col: int, title: str, initial: str) -> Any:
        card = ctk.CTkFrame(parent, corner_radius=14, border_width=1, border_color=("#cbd5e1", "#1e293b"))
        card.grid(row=0, column=col, sticky="ew", padx=(0 if col == 0 else 8, 0))
        ctk.CTkLabel(card, text=title, font=ctk.CTkFont(family=FONT, size=11), text_color=("#64748b", "#94a3b8")).pack(anchor="w", padx=14, pady=(10, 2))
        val_lbl = ctk.CTkLabel(card, text=initial, font=ctk.CTkFont(family=FONT, size=17, weight="bold"))
        val_lbl.pack(anchor="w", padx=14, pady=(0, 10))
        return val_lbl

    m_state_val = _metric_card(metrics, 0, "当前保护状态", "已锁定")
    m_bp_val = _metric_card(metrics, 1, "已授权蓝图数", "0")
    m_friend_val = _metric_card(metrics, 2, "好友白名单数", str(controller.friends.snapshot()["count"]))

    # Vault Card
    vault_card = ctk.CTkFrame(v_main, corner_radius=14, border_width=1, border_color=("#cbd5e1", "#1e293b"))
    vault_card.grid(row=1, column=0, sticky="ew", pady=(0, 14))
    vault_card.grid_columnconfigure(1, weight=1)

    ctk.CTkLabel(
        vault_card,
        text="1. 本地加密密钥（目录或单模型 .oas.json · 绝不写入 .vrca）",
        font=ctk.CTkFont(family=FONT, size=14, weight="bold"),
    ).grid(row=0, column=0, columnspan=3, sticky="w", padx=16, pady=(14, 10))

    vault_var = ctk.StringVar(value=controller.vault_path)
    pass_var = ctk.StringVar(value="")

    ctk.CTkLabel(vault_card, text="密钥目录/文件", font=ctk.CTkFont(family=FONT, size=12)).grid(row=1, column=0, sticky="w", padx=(16, 8), pady=6)
    ctk.CTkEntry(vault_card, textvariable=vault_var, height=36, corner_radius=8).grid(row=1, column=1, sticky="ew", padx=4, pady=6)

    def browse_vault_dir() -> None:
        d = filedialog.askdirectory(title="选择 OpenAvatarShield 密钥目录")
        if d:
            vault_var.set(d)

    def browse_vault_file() -> None:
        p = filedialog.askopenfilename(title="选择单个模型密钥 .oas.json", filetypes=[("OAS Key", "*.oas.json *.json"), ("All", "*.*")])
        if p:
            vault_var.set(p)

    browse_row = ctk.CTkFrame(vault_card, fg_color="transparent")
    browse_row.grid(row=1, column=2, padx=(6, 16), pady=6, sticky="e")
    ctk.CTkButton(browse_row, text="选目录", width=66, height=36, corner_radius=8, fg_color="#334155", hover_color="#475569", command=browse_vault_dir).pack(side="left", padx=(0, 6))
    ctk.CTkButton(browse_row, text="选单文件", width=74, height=36, corner_radius=8, fg_color="#334155", hover_color="#475569", command=browse_vault_file).pack(side="left")

    ctk.CTkLabel(vault_card, text="解锁口令", font=ctk.CTkFont(family=FONT, size=12)).grid(row=2, column=0, sticky="w", padx=(16, 8), pady=(6, 14))
    pw_wrap = ctk.CTkFrame(vault_card, fg_color="transparent")
    pw_wrap.grid(row=2, column=1, sticky="ew", padx=4, pady=(6, 14))
    pw_wrap.grid_columnconfigure(0, weight=1)

    pass_entry = ctk.CTkEntry(pw_wrap, textvariable=pass_var, show="*", height=36, corner_radius=8, placeholder_text="输入与 Unity Inspector 一致的本地口令")
    pass_entry.grid(row=0, column=0, sticky="ew")

    show_pw_var = ctk.BooleanVar(value=False)
    ctk.CTkSwitch(
        pw_wrap,
        text="显示",
        variable=show_pw_var,
        width=68,
        command=lambda: pass_entry.configure(show="" if show_pw_var.get() else "*"),
    ).grid(row=0, column=1, padx=(10, 0))

    bp_var = ctk.StringVar(value="(请先解锁密钥库)")
    bp_menu = ctk.CTkOptionMenu(v_main, variable=bp_var, values=["(请先解锁密钥库)"], height=36, corner_radius=8)

    def do_load_vault() -> None:
        try:
            res = controller.unlock_vault(vault_var.get(), pass_var.get())
            bps = res["blueprints"]
            if bps:
                bp_menu.configure(values=bps)
                if bp_var.get() not in bps:
                    bp_var.set(bps[0])
            msg = f"成功加载 {res['count']} 个授权蓝图！"
            if res.get("skipped"):
                msg += f"\n已跳过 {len(res['skipped'])} 条口令不匹配的历史记录。"
            messagebox.showinfo("密钥库已解锁", msg)
        except Exception as exc:
            messagebox.showerror("加载失败", str(exc))

    def do_create_demo() -> None:
        dlg = ctk.CTkInputDialog(text="请输入 Avatar Blueprint ID (例如 avtr_xxxx):", title="新建测试密钥条目")
        bp = dlg.get_input()
        if not bp:
            return
        pw = pass_var.get()
        if not pw:
            pw_dlg = ctk.CTkInputDialog(text="请输入密钥库口令:", title="设置密钥库口令")
            pw = pw_dlg.get_input() or ""
            if not pw:
                return
            pass_var.set(pw)
        try:
            controller.create_demo_entry(vault_var.get(), pw, bp.strip())
            do_load_vault()
        except Exception as exc:
            messagebox.showerror("创建失败", str(exc))

    vault_btns = ctk.CTkFrame(vault_card, fg_color="transparent")
    vault_btns.grid(row=2, column=2, padx=(6, 16), pady=(6, 14), sticky="e")
    ctk.CTkButton(vault_btns, text="解锁密钥库", width=98, height=36, corner_radius=8, fg_color="#0ea5e9", hover_color="#0284c7", font=ctk.CTkFont(family=FONT, size=12, weight="bold"), command=do_load_vault).pack(side="left", padx=(0, 6))
    ctk.CTkButton(vault_btns, text="测试条目", width=78, height=36, corner_radius=8, fg_color="#475569", hover_color="#64748b", command=do_create_demo).pack(side="left")

    # Unlock Control Card
    ctrl_card = ctk.CTkFrame(v_main, corner_radius=14, border_width=1, border_color=("#cbd5e1", "#1e293b"))
    ctrl_card.grid(row=2, column=0, sticky="ew")
    ctrl_card.grid_columnconfigure(1, weight=1)

    ctk.CTkLabel(
        ctrl_card,
        text="2. 实时解锁控制与进度 (OSC -> VRChat)",
        font=ctk.CTkFont(family=FONT, size=14, weight="bold"),
    ).grid(row=0, column=0, columnspan=2, sticky="w", padx=16, pady=(14, 10))

    ctk.CTkLabel(ctrl_card, text="目标蓝图", font=ctk.CTkFont(family=FONT, size=12)).grid(row=1, column=0, sticky="w", padx=(16, 10), pady=6)
    bp_menu.grid(in_=ctrl_card, row=1, column=1, sticky="ew", padx=(0, 16), pady=6)

    prog_lbl = ctk.CTkLabel(ctrl_card, text="解密进度: 0%", font=ctk.CTkFont(family=FONT, size=12), text_color=("#475569", "#94a3b8"))
    prog_lbl.grid(row=2, column=0, columnspan=2, sticky="w", padx=16, pady=(8, 4))

    prog_bar = ctk.CTkProgressBar(ctrl_card, height=16, corner_radius=8, progress_color="#10b981")
    prog_bar.set(0.0)
    prog_bar.grid(row=3, column=0, columnspan=2, sticky="ew", padx=16, pady=(0, 14))

    def _bg_call(fn: Any) -> None:
        def _runner() -> None:
            try:
                fn()
            except Exception as exc:
                app.after(0, lambda e=exc: messagebox.showerror("操作失败", str(e)))
        threading.Thread(target=_runner, daemon=True).start()

    def do_unlock_avatar() -> None:
        bp = bp_var.get().strip()
        if not bp or bp.startswith("("):
            messagebox.showwarning("提示", "请先解锁密钥库并选择一个授权蓝图。")
            return
        _bg_call(lambda: controller.manual_unlock(bp))

    def do_lock_avatar() -> None:
        _bg_call(controller.manual_lock)

    act_row = ctk.CTkFrame(ctrl_card, fg_color="transparent")
    act_row.grid(row=4, column=0, columnspan=2, sticky="w", padx=16, pady=(0, 16))
    ctk.CTkButton(
        act_row,
        text="一键解锁 (发送 56-bit 密钥)",
        height=42,
        corner_radius=10,
        fg_color="#10b981",
        hover_color="#059669",
        text_color="#052e16",
        font=ctk.CTkFont(family=FONT, size=13, weight="bold"),
        command=do_unlock_avatar,
    ).pack(side="left", padx=(0, 12))
    ctk.CTkButton(
        act_row,
        text="一键上锁 (归零 / 切回替代模型)",
        height=42,
        corner_radius=10,
        fg_color="#ef4444",
        hover_color="#dc2626",
        font=ctk.CTkFont(family=FONT, size=13, weight="bold"),
        command=do_lock_avatar,
    ).pack(side="left")

    # ---- View 2: Friend Guard ----
    v_friends = ctk.CTkFrame(app, fg_color="transparent")
    v_friends.grid_columnconfigure(0, weight=1)
    v_friends.grid_rowconfigure(2, weight=1)
    views["friends"] = v_friends

    fg_card = ctk.CTkFrame(v_friends, corner_radius=14, border_width=1, border_color=("#cbd5e1", "#1e293b"))
    fg_card.grid(row=0, column=0, sticky="ew", pady=(0, 12))
    fg_card.grid_columnconfigure(1, weight=1)

    friend_auto_var = ctk.BooleanVar(value=controller.friend_only_auto_lock)
    ctk.CTkSwitch(
        fg_card,
        text="开启「仅好友可见」自动上锁（房间出现非白名单玩家时自动归零上锁）",
        variable=friend_auto_var,
        font=ctk.CTkFont(family=FONT, size=13, weight="bold"),
        command=lambda: controller.update_room_settings(friend_only_auto_lock=friend_auto_var.get()),
    ).grid(row=0, column=0, columnspan=3, sticky="w", padx=16, pady=(14, 6))

    log_dir_var = ctk.StringVar(value=str(controller.watcher.log_dir or ""))
    ctk.CTkLabel(fg_card, text="VRC 日志目录", font=ctk.CTkFont(family=FONT, size=12)).grid(row=1, column=0, sticky="w", padx=(16, 8), pady=(6, 14))
    ctk.CTkEntry(fg_card, textvariable=log_dir_var, height=34, corner_radius=8).grid(row=1, column=1, sticky="ew", padx=4, pady=(6, 14))

    def browse_log_dir() -> None:
        d = filedialog.askdirectory(title="选择 VRChat LocalLow 日志目录")
        if d:
            log_dir_var.set(d)
            controller.update_room_settings(vrc_log_dir=d)

    ctk.CTkButton(fg_card, text="选择目录", width=88, height=34, corner_radius=8, fg_color="#334155", hover_color="#475569", command=browse_log_dir).grid(row=1, column=2, padx=(6, 16), pady=(6, 14))

    wl_card = ctk.CTkFrame(v_friends, corner_radius=14, border_width=1, border_color=("#cbd5e1", "#1e293b"))
    wl_card.grid(row=1, column=0, sticky="ew", pady=(0, 12))
    wl_card.grid_columnconfigure(0, weight=1)

    add_friend_var = ctk.StringVar()
    wl_row = ctk.CTkFrame(wl_card, fg_color="transparent")
    wl_row.pack(fill="x", padx=14, pady=12)
    ctk.CTkEntry(wl_row, textvariable=add_friend_var, placeholder_text="输入好友昵称或 usr_ID", height=34, corner_radius=8).pack(side="left", fill="x", expand=True, padx=(0, 8))

    def do_add_friend() -> None:
        val = add_friend_var.get().strip()
        if not val:
            return
        if val.startswith("usr_"):
            controller.friends.add_friend(user_id=val)
        else:
            controller.friends.add_friend(display_name=val)
        add_friend_var.set("")
        if controller.daemon:
            controller.daemon.evaluate_room_policy()

    def do_import_vrc_json() -> None:
        p = filedialog.askopenfilename(title="导入 VRChat Friends API JSON", filetypes=[("JSON", "*.json"), ("All", "*.*")])
        if not p:
            return
        try:
            n = controller.friends.import_vrchat_friends_json(Path(p).read_text(encoding="utf-8"))
            messagebox.showinfo("导入成功", f"已导入 {n} 位 isFriend 好友。")
        except Exception as exc:
            messagebox.showerror("导入失败", str(exc))

    ctk.CTkButton(wl_row, text="加入白名单", width=96, height=34, corner_radius=8, fg_color="#10b981", hover_color="#059669", text_color="#052e16", command=do_add_friend).pack(side="left", padx=4)
    ctk.CTkButton(wl_row, text="导入 VRC JSON", width=114, height=34, corner_radius=8, fg_color="#334155", hover_color="#475569", command=do_import_vrc_json).pack(side="left", padx=4)

    players_scroll = ctk.CTkScrollableFrame(v_friends, corner_radius=14, label_text="当前房间玩家列表（实时监听 output_log_*.txt）")
    players_scroll.grid(row=2, column=0, sticky="nsew")
    last_players_sig: list[Any] = [None]

    # ---- View 3: OSC Ports & Live Logs ----
    v_osc = ctk.CTkFrame(app, fg_color="transparent")
    v_osc.grid_columnconfigure(0, weight=1)
    v_osc.grid_rowconfigure(1, weight=1)
    views["osc"] = v_osc

    port_card = ctk.CTkFrame(v_osc, corner_radius=14, border_width=1, border_color=("#cbd5e1", "#1e293b"))
    port_card.grid(row=0, column=0, sticky="ew", pady=(0, 12))
    p_row = ctk.CTkFrame(port_card, fg_color="transparent")
    p_row.pack(fill="x", padx=14, pady=12)

    lp_var = ctk.StringVar(value=str(controller.listen_port))
    sp_var = ctk.StringVar(value=str(controller.send_port))
    rf_var = ctk.StringVar(value=str(controller.refresh_interval))

    ctk.CTkLabel(p_row, text="监听端口 (VRC Out)").pack(side="left", padx=(0, 6))
    ctk.CTkEntry(p_row, textvariable=lp_var, width=78, height=34, corner_radius=8).pack(side="left", padx=(0, 12))
    ctk.CTkLabel(p_row, text="发送端口 (VRC In)").pack(side="left", padx=(0, 6))
    ctk.CTkEntry(p_row, textvariable=sp_var, width=78, height=34, corner_radius=8).pack(side="left", padx=(0, 12))
    ctk.CTkLabel(p_row, text="刷新间隔(秒)").pack(side="left", padx=(0, 6))
    ctk.CTkEntry(p_row, textvariable=rf_var, width=64, height=34, corner_radius=8).pack(side="left", padx=(0, 12))

    def do_start_osc() -> None:
        try:
            controller.start_osc(int(lp_var.get()), int(sp_var.get()), float(rf_var.get()))
        except Exception as exc:
            messagebox.showerror("启动失败", str(exc))

    def do_stop_osc() -> None:
        controller.stop_osc()

    def toggle_osc() -> None:
        if controller.get_status()["running"]:
            do_stop_osc()
        else:
            do_start_osc()

    quick_osc_btn.configure(command=toggle_osc)

    ctk.CTkButton(p_row, text="启动 OSC", width=88, height=34, corner_radius=8, fg_color="#0ea5e9", hover_color="#0284c7", command=do_start_osc).pack(side="left", padx=4)
    ctk.CTkButton(p_row, text="停止", width=68, height=34, corner_radius=8, fg_color="#475569", hover_color="#64748b", command=do_stop_osc).pack(side="left", padx=4)

    log_box = ctk.CTkTextbox(v_osc, corner_radius=14, font=ctk.CTkFont(family="Consolas", size=12))
    log_box.grid(row=1, column=0, sticky="nsew")
    log_box.configure(state="disabled")
    last_log_count = [0]

    select_view("main")

    def poll_ui() -> None:
        st = controller.get_status()
        if st["running"]:
            quick_osc_btn.configure(text="停止 OSC 服务", fg_color="#475569", hover_color="#64748b")
            if st["is_unlocked"]:
                status_badge.configure(text="● 已解锁", fg_color="#064e3b", text_color="#6ee7b7")
            else:
                status_badge.configure(text=f"● 监听中 :{st['listen_port']}", fg_color="#1e3a5f", text_color="#38bdf8")
        else:
            quick_osc_btn.configure(text="启动 OSC 服务", fg_color="#0ea5e9", hover_color="#0284c7")
            status_badge.configure(text="● OSC 未启动", fg_color=("#cbd5e1", "#1e293b"), text_color=("#334155", "#94a3b8"))

        state_str = "已解锁" if st["is_unlocked"] else ("好友守卫上锁" if st["locked_by_friend_guard"] else "已锁定")
        m_state_val.configure(text=state_str, text_color="#10b981" if st["is_unlocked"] else ("#f59e0b" if st["locked_by_friend_guard"] else "#e2e8f0"))
        m_bp_val.configure(text=str(len(st["blueprints"])))
        m_friend_val.configure(text=str(st["friends"]["count"]))

        prog_val = max(0.0, min(1.0, float(st["progress"])))
        prog_bar.set(prog_val)
        mode_tag = "20-bit 异步 TDM" if st.get("active_sync_mode") == "async20" else "64-bit 同步直传"
        salt_tag = " · avtr_加盐" if st.get("active_avtr_salted") else ""
        prog_lbl.configure(text=f"解密进度: {prog_val * 100.0:.0f}% | 协议: {mode_tag}{salt_tag} | 当前蓝图: {st['active_blueprint'] or '-'}")

        players = st["room_players"]
        sig = [(p["display_name"], p.get("user_id", ""), p["is_friend"], p.get("joined_utc", "")) for p in players]
        if sig != last_players_sig[0]:
            last_players_sig[0] = sig
            for child in players_scroll.winfo_children():
                child.destroy()
            if not players:
                ctk.CTkLabel(players_scroll, text="暂无房间玩家记录（进入 VRChat 房间后自动更新）", text_color="#94a3b8").pack(anchor="w", padx=10, pady=8)
            else:
                for p in players:
                    row = ctk.CTkFrame(players_scroll, corner_radius=8)
                    row.pack(fill="x", pady=3, padx=4)
                    badge_txt = "好友 (isFriend)" if p["is_friend"] else "陌生人"
                    badge_col = "#064e3b" if p["is_friend"] else "#7f1d1d"
                    badge_fg = "#6ee7b7" if p["is_friend"] else "#fca5a5"
                    ctk.CTkLabel(row, text=f"{p['display_name']}  {p.get('user_id', '')}", font=ctk.CTkFont(family=FONT, size=12)).pack(side="left", padx=10, pady=6)
                    ctk.CTkLabel(row, text=badge_txt, corner_radius=8, fg_color=badge_col, text_color=badge_fg, padx=8, pady=2, font=ctk.CTkFont(family=FONT, size=11, weight="bold")).pack(side="right", padx=10, pady=6)

        logs = st["logs"]
        if len(logs) != last_log_count[0]:
            last_log_count[0] = len(logs)
            log_box.configure(state="normal")
            log_box.delete("1.0", "end")
            for entry in logs[-150:]:
                log_box.insert("end", f"[{entry['time']}] {entry['message']}\n")
            log_box.see("end")
            log_box.configure(state="disabled")

        app.after(400, poll_ui)

    def on_close() -> None:
        controller.stop_osc()
        app.destroy()

    app.protocol("WM_DELETE_WINDOW", on_close)
    app.after(200, poll_ui)
    app.mainloop()


# ---------------------------------------------------------------------------
# Tier 3 (Legacy --ui tk Fallback): Stdlib Dark tkinter / ttk Window
# ---------------------------------------------------------------------------
def run_tk_gui(controller: CompanionController) -> None:
    if sys.platform == "win32":
        try:
            import ctypes
            ctypes.windll.shcore.SetProcessDpiAwareness(1)
        except Exception:
            pass

    import tkinter as tk
    from tkinter import filedialog, messagebox, simpledialog, ttk

    BG = "#0f172a"
    CARD = "#1e293b"
    FG = "#e2e8f0"
    MUTED = "#94a3b8"
    ACCENT = "#38bdf8"
    GREEN = "#10b981"
    RED = "#ef4444"

    root = tk.Tk()
    root.title("OpenAvatarShield 1.0 — VRChat OSC 本地密钥解锁助手")
    root.geometry("940x700")
    root.minsize(820, 600)
    root.configure(bg=BG)

    font_family = "Microsoft YaHei UI" if sys.platform == "win32" else "Sans"
    style = ttk.Style(root)
    try:
        style.theme_use("clam")
    except Exception:
        pass
    style.configure(".", background=BG, foreground=FG, font=(font_family, 10))
    style.configure("TFrame", background=BG)
    style.configure("Card.TFrame", background=CARD)
    style.configure("TLabel", background=BG, foreground=FG)
    style.configure("Card.TLabel", background=CARD, foreground=FG)
    style.configure("Muted.TLabel", background=CARD, foreground=MUTED, font=(font_family, 9))
    style.configure("TNotebook", background=BG, borderwidth=0)
    style.configure("TNotebook.Tab", background=CARD, foreground=FG, padding=(14, 8))
    style.map("TNotebook.Tab", background=[("selected", "#334155")], foreground=[("selected", ACCENT)])
    style.configure("Treeview", background="#0b1220", fieldbackground="#0b1220", foreground=FG, rowheight=24)
    style.configure("Treeview.Heading", background=CARD, foreground=ACCENT)
    style.configure("Blue.Horizontal.TProgressbar", troughcolor="#0b1220", background=ACCENT, thickness=18)

    header = ttk.Frame(root, style="Card.TFrame", padding=14)
    header.pack(fill="x", padx=12, pady=(12, 6))
    ttk.Label(header, text="OpenAvatarShield 1.0 · OSC 本地密钥解锁助手", style="Card.TLabel", font=(font_family, 13, "bold")).pack(side="left")
    status_pill = tk.Label(header, text="● 未启动 OSC", bg="#334155", fg=MUTED, padx=10, pady=3, font=(font_family, 9, "bold"))
    status_pill.pack(side="right")

    nb = ttk.Notebook(root)
    nb.pack(fill="both", expand=True, padx=12, pady=6)

    tab_main = ttk.Frame(nb, padding=10)
    nb.add(tab_main, text="  主控台 · 密钥与进度  ")

    vault_card = ttk.Frame(tab_main, style="Card.TFrame", padding=12)
    vault_card.pack(fill="x", pady=(0, 10))
    ttk.Label(vault_card, text="1. 本地加密密钥（目录或单模型 .oas.json · 绝不入 .vrca）", style="Card.TLabel", font=(font_family, 10, "bold")).grid(row=0, column=0, columnspan=4, sticky="w", pady=(0, 8))

    vault_var = tk.StringVar(value=controller.vault_path)
    pass_var = tk.StringVar(value="")

    ttk.Label(vault_card, text="密钥目录/文件:", style="Card.TLabel").grid(row=1, column=0, sticky="w", padx=(0, 6))
    tk.Entry(vault_card, textvariable=vault_var, bg="#0b1220", fg=FG, insertbackground=FG, width=50).grid(row=1, column=1, sticky="ew", padx=4)

    def browse_vault_dir() -> None:
        d = filedialog.askdirectory(title="选择 OpenAvatarShield 密钥目录")
        if d:
            vault_var.set(d)

    def browse_vault_file() -> None:
        p = filedialog.askopenfilename(title="选择单个模型密钥 .oas.json", filetypes=[("OAS Key", "*.oas.json *.json"), ("All", "*.*")])
        if p:
            vault_var.set(p)

    tk.Button(vault_card, text="选目录", command=browse_vault_dir, bg="#334155", fg=FG, relief="flat", padx=8).grid(row=1, column=2, padx=2)
    tk.Button(vault_card, text="选文件", command=browse_vault_file, bg="#334155", fg=FG, relief="flat", padx=8).grid(row=1, column=3, padx=2)

    ttk.Label(vault_card, text="解锁口令:", style="Card.TLabel").grid(row=2, column=0, sticky="w", padx=(0, 6), pady=(8, 0))
    pass_row = ttk.Frame(vault_card, style="Card.TFrame")
    pass_row.grid(row=2, column=1, sticky="w", padx=4, pady=(8, 0))
    pass_entry = tk.Entry(pass_row, textvariable=pass_var, show="*", bg="#0b1220", fg=FG, insertbackground=FG, width=28)
    pass_entry.pack(side="left")
    show_pass_var = tk.BooleanVar(value=False)

    tk.Checkbutton(
        pass_row,
        text="显示口令",
        variable=show_pass_var,
        command=lambda: pass_entry.configure(show="" if show_pass_var.get() else "*"),
        bg=CARD,
        fg=MUTED,
        selectcolor="#0b1220",
        activebackground=CARD,
        activeforeground=FG,
    ).pack(side="left", padx=(6, 0))

    bp_var = tk.StringVar(value="")
    bp_combo = ttk.Combobox(tab_main, textvariable=bp_var, state="readonly", width=52)

    def do_load_vault() -> None:
        try:
            res = controller.unlock_vault(vault_var.get(), pass_var.get())
            bps = res["blueprints"]
            bp_combo["values"] = bps
            if bps and bp_var.get() not in bps:
                bp_var.set(bps[0])
            messagebox.showinfo("密钥库已解锁", f"成功加载 {res['count']} 个授权蓝图！")
        except Exception as exc:
            messagebox.showerror("加载失败", str(exc))

    def do_create_demo() -> None:
        bp = simpledialog.askstring("创建测试密钥条目", "请输入 Avatar Blueprint ID (例如 avtr_xxxx):", parent=root)
        if not bp:
            return
        pw = pass_var.get() or simpledialog.askstring("设置密钥库口令", "请输入口令:", show="*", parent=root)
        if not pw:
            return
        pass_var.set(pw)
        try:
            controller.create_demo_entry(vault_var.get(), pw, bp.strip())
            do_load_vault()
        except Exception as exc:
            messagebox.showerror("创建失败", str(exc))

    btn_row = ttk.Frame(vault_card, style="Card.TFrame")
    btn_row.grid(row=2, column=2, columnspan=2, sticky="e", pady=(8, 0))
    tk.Button(btn_row, text="解锁密钥库", command=do_load_vault, bg=ACCENT, fg="#0f172a", relief="flat", padx=12, font=(font_family, 9, "bold")).pack(side="left", padx=4)
    tk.Button(btn_row, text="新建测试条目", command=do_create_demo, bg="#475569", fg=FG, relief="flat", padx=10).pack(side="left", padx=4)
    vault_card.columnconfigure(1, weight=1)

    ctrl_card = ttk.Frame(tab_main, style="Card.TFrame", padding=14)
    ctrl_card.pack(fill="x", pady=(0, 10))
    ttk.Label(ctrl_card, text="2. 实时解锁控制与进度条 (OSC -> VRChat)", style="Card.TLabel", font=(font_family, 10, "bold")).pack(anchor="w")

    sel_row = ttk.Frame(ctrl_card, style="Card.TFrame")
    sel_row.pack(fill="x", pady=8)
    ttk.Label(sel_row, text="目标蓝图 (Blueprint ID):", style="Card.TLabel").pack(side="left", padx=(0, 8))
    bp_combo.pack(in_=sel_row, side="left", fill="x", expand=True)

    prog_var = tk.DoubleVar(value=0.0)
    prog_label = ttk.Label(ctrl_card, text="当前状态: 已锁定 (0%)", style="Muted.TLabel")
    prog_label.pack(anchor="w", pady=(4, 4))
    ttk.Progressbar(ctrl_card, variable=prog_var, maximum=100.0, style="Blue.Horizontal.TProgressbar").pack(fill="x", pady=(0, 10))

    def _safe_call(fn: Any) -> None:
        try:
            fn()
        except Exception as exc:
            root.after(0, lambda e=exc: messagebox.showerror("操作失败", str(e)))

    act_row = ttk.Frame(ctrl_card, style="Card.TFrame")
    act_row.pack(fill="x")
    tk.Button(act_row, text="一键解锁 (发送 56-bit 密钥)", command=lambda: threading.Thread(target=lambda: _safe_call(lambda: controller.manual_unlock(bp_var.get().strip())), daemon=True).start(), bg=GREEN, fg="#052e16", relief="flat", padx=16, pady=8, font=(font_family, 10, "bold")).pack(side="left", padx=(0, 10))
    tk.Button(act_row, text="一键上锁 (归零 / 切回替代模型)", command=lambda: threading.Thread(target=lambda: _safe_call(controller.manual_lock), daemon=True).start(), bg=RED, fg="white", relief="flat", padx=16, pady=8, font=(font_family, 10, "bold")).pack(side="left")

    tab_osc = ttk.Frame(nb, padding=10)
    nb.add(tab_osc, text="  OSC 端口与实时日志  ")
    port_card = ttk.Frame(tab_osc, style="Card.TFrame", padding=12)
    port_card.pack(fill="x", pady=(0, 8))
    lp_var = tk.StringVar(value=str(controller.listen_port))
    sp_var = tk.StringVar(value=str(controller.send_port))
    rf_var = tk.StringVar(value=str(controller.refresh_interval))
    tk.Button(port_card, text="启动 OSC 服务", command=lambda: controller.start_osc(int(lp_var.get()), int(sp_var.get()), float(rf_var.get())), bg=ACCENT, fg="#0f172a", relief="flat", padx=12, font=(font_family, 9, "bold")).pack(side="left", padx=4)
    tk.Button(port_card, text="停止", command=controller.stop_osc, bg="#475569", fg=FG, relief="flat", padx=10).pack(side="left", padx=4)

    log_box = tk.Text(tab_osc, bg="#0b1220", fg="#cbd5e1", font=("Consolas", 9), state="disabled", relief="flat")
    log_box.pack(fill="both", expand=True)
    last_log_count = [0]

    def poll_ui() -> None:
        st = controller.get_status()
        status_pill.configure(
            text=f"● 已解锁 ({st['active_blueprint'] or '-'})" if st["is_unlocked"] else (f"● 运行中 (:{st['listen_port']})" if st["running"] else "● 未启动 OSC")
        )
        prog_var.set(st["progress"] * 100.0)
        prog_label.configure(text=f"当前状态: {'已解锁' if st['is_unlocked'] else '已锁定'} ({st['progress'] * 100.0:.0f}%) | 蓝图: {len(st['blueprints'])} | 好友: {st['friends']['count']}")
        logs = st["logs"]
        if len(logs) != last_log_count[0]:
            last_log_count[0] = len(logs)
            log_box.configure(state="normal")
            log_box.delete("1.0", "end")
            for entry in logs[-120:]:
                log_box.insert("end", f"[{entry['time']}] {entry['message']}\n")
            log_box.see("end")
            log_box.configure(state="disabled")
        root.after(400, poll_ui)

    root.protocol("WM_DELETE_WINDOW", lambda: (controller.stop_osc(), root.destroy()))
    root.after(200, poll_ui)
    root.mainloop()


# ---------------------------------------------------------------------------
# Tier 2 (Modern Glassmorphic Local SPA Web App / Fallback / --ui web)
# ---------------------------------------------------------------------------
WEB_DASHBOARD_HTML = """<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>OpenAvatarShield 1.0 · VRChat OSC 本地密钥解锁助手</title>
<style>
  :root {
    --bg: #080e1c;
    --sidebar: #0b1326;
    --card: rgba(20, 30, 52, 0.85);
    --border: rgba(148, 163, 184, 0.16);
    --fg: #e2e8f0;
    --muted: #94a3b8;
    --accent: #38bdf8;
    --emerald: #10b981;
    --danger: #ef4444;
    --amber: #f59e0b;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    min-height: 100vh;
    font-family: "Microsoft YaHei UI", system-ui, -apple-system, sans-serif;
    background: radial-gradient(circle at 15% 10%, #102042 0%, var(--bg) 55%);
    color: var(--fg);
    display: flex;
  }
  .sidebar {
    width: 240px;
    background: var(--sidebar);
    border-right: 1px solid var(--border);
    padding: 24px 16px;
    display: flex;
    flex-direction: column;
    gap: 8px;
    flex-shrink: 0;
  }
  .brand { font-size: 19px; font-weight: 800; color: var(--accent); letter-spacing: 0.3px; }
  .sub { font-size: 12px; color: var(--muted); margin-bottom: 12px; }
  .pill {
    padding: 8px 12px;
    border-radius: 999px;
    background: rgba(51, 65, 85, 0.5);
    color: var(--muted);
    font-size: 12px;
    font-weight: 700;
    margin-bottom: 14px;
    text-align: center;
  }
  .pill.on { background: rgba(14, 165, 233, 0.18); color: var(--accent); }
  .pill.unlocked { background: rgba(16, 185, 129, 0.2); color: #6ee7b7; }
  .nav-btn {
    border: none;
    background: transparent;
    color: #cbd5e1;
    text-align: left;
    padding: 11px 14px;
    border-radius: 10px;
    font-size: 13px;
    font-weight: 600;
    cursor: pointer;
    transition: background 0.15s, color 0.15s;
  }
  .nav-btn:hover { background: rgba(51, 65, 85, 0.45); }
  .nav-btn.active { background: rgba(56, 189, 248, 0.16); color: var(--accent); }
  .spacer { flex: 1; }
  .main { flex: 1; padding: 24px 28px; overflow-y: auto; max-width: 1080px; }
  .metrics { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; margin-bottom: 16px; }
  .metric {
    background: var(--card);
    border: 1px solid var(--border);
    border-radius: 14px;
    padding: 14px 16px;
    backdrop-filter: blur(10px);
  }
  .metric .k { font-size: 12px; color: var(--muted); margin-bottom: 4px; }
  .metric .v { font-size: 20px; font-weight: 800; }
  .card {
    background: var(--card);
    border: 1px solid var(--border);
    border-radius: 14px;
    padding: 18px 20px;
    margin-bottom: 16px;
    backdrop-filter: blur(10px);
  }
  .card h2 { margin: 0 0 12px; font-size: 15px; font-weight: 700; color: #f8fafc; }
  .row { display: flex; gap: 10px; flex-wrap: wrap; align-items: center; margin: 10px 0; }
  input, select {
    background: #070d19;
    color: var(--fg);
    border: 1px solid rgba(148, 163, 184, 0.25);
    border-radius: 8px;
    padding: 9px 12px;
    font-size: 13px;
    outline: none;
  }
  input:focus, select:focus { border-color: var(--accent); }
  button.btn {
    border: none;
    border-radius: 9px;
    padding: 9px 16px;
    font-size: 13px;
    font-weight: 700;
    cursor: pointer;
    transition: opacity 0.15s, transform 0.1s;
  }
  button.btn:hover { opacity: 0.92; }
  button.btn:active { transform: scale(0.98); }
  .btn-pri { background: linear-gradient(135deg, #38bdf8, #0284c7); color: #082f49; }
  .btn-ok { background: linear-gradient(135deg, #34d399, #10b981); color: #052e16; }
  .btn-err { background: linear-gradient(135deg, #f87171, #ef4444); color: #fff; }
  .btn-mut { background: #334155; color: #e2e8f0; }
  .bar-bg { width: 100%; height: 14px; background: #070d19; border-radius: 999px; overflow: hidden; margin: 10px 0 14px; }
  .bar-fill { height: 100%; width: 0%; background: linear-gradient(90deg, #38bdf8, #10b981); transition: width 0.25s ease; }
  .view { display: none; }
  .view.active { display: block; }
  table { width: 100%; border-collapse: collapse; font-size: 13px; }
  th, td { text-align: left; padding: 9px 10px; border-bottom: 1px solid var(--border); }
  th { color: var(--muted); font-weight: 600; }
  .tag { display: inline-block; padding: 3px 9px; border-radius: 999px; font-size: 11px; font-weight: 700; }
  .tag-ok { background: rgba(16, 185, 129, 0.2); color: #6ee7b7; }
  .tag-warn { background: rgba(239, 68, 68, 0.2); color: #fca5a5; }
  pre {
    background: #060b16;
    border: 1px solid var(--border);
    padding: 12px;
    border-radius: 10px;
    height: 320px;
    overflow: auto;
    font-family: Consolas, ui-monospace, monospace;
    font-size: 12px;
    line-height: 1.5;
    margin: 0;
  }
  #toast {
    position: fixed;
    right: 22px;
    bottom: 22px;
    background: #1e293b;
    border: 1px solid var(--accent);
    color: #f8fafc;
    padding: 10px 16px;
    border-radius: 10px;
    font-size: 13px;
    display: none;
    box-shadow: 0 10px 25px rgba(0, 0, 0, 0.45);
  }
</style>
</head>
<body>
<aside class="sidebar">
  <div class="brand">OpenAvatarShield</div>
  <div class="sub">v1.0.3 · OSC 本地密钥解锁助手</div>
  <div id="pill" class="pill">● OSC 未启动</div>
  <button class="nav-btn active" onclick="showTab('main', this)">主控台 · 密钥与解锁</button>
  <button class="nav-btn" onclick="showTab('friends', this)">好友守卫 (isFriend)</button>
  <button class="nav-btn" onclick="showTab('osc', this)">OSC 端口与实时日志</button>
  <div class="spacer"></div>
  <button id="quickOsc" class="btn btn-pri" onclick="toggleOsc()">启动 OSC 服务</button>
</aside>

<main class="main">
  <section id="view-main" class="view active">
    <div class="metrics">
      <div class="metric"><div class="k">当前保护状态</div><div id="mState" class="v">已锁定</div></div>
      <div class="metric"><div class="k">已授权蓝图数</div><div id="mBp" class="v">0</div></div>
      <div class="metric"><div class="k">好友白名单数</div><div id="mFriend" class="v">0</div></div>
    </div>

    <div class="card">
      <h2>1. 本地加密密钥（目录或单模型 .oas.json · 绝不写入 .vrca）</h2>
      <div class="row">
        <input id="vp" value="OpenAvatarShieldVault" style="flex:1" placeholder="密钥目录路径或单个 <蓝图ID>.oas.json 路径">
      </div>
      <div class="row">
        <input id="pw" type="password" style="flex:1" placeholder="输入与 Unity Inspector 一致的本地口令">
        <label style="font-size:12px;color:var(--muted);cursor:pointer"><input type="checkbox" onchange="document.getElementById('pw').type=this.checked?'text':'password'"> 显示</label>
        <button class="btn btn-pri" onclick="unlockVault()">解锁密钥库</button>
        <button class="btn btn-mut" onclick="createDemo()">新建测试条目</button>
      </div>
    </div>

    <div class="card">
      <h2>2. 实时解锁控制与进度 (OSC -> VRChat)</h2>
      <div class="row">
        <select id="bpSel" style="flex:1"></select>
      </div>
      <div id="progText" style="font-size:12px;color:var(--muted)">解密进度: 0%</div>
      <div class="bar-bg"><div id="bar" class="bar-fill"></div></div>
      <div class="row">
        <button class="btn btn-ok" onclick="post('/api/osc/unlock',{blueprint_id:bpSel.value},'已发送 56-bit 解锁密钥')">一键解锁 (发送 56-bit 密钥)</button>
        <button class="btn btn-err" onclick="post('/api/osc/lock',{},'已发送归零上锁指令')">一键上锁 (归零 / 切回替代模型)</button>
      </div>
    </div>
  </section>

  <section id="view-friends" class="view">
    <div class="card">
      <h2>好友可见守卫 (isFriend Guard)</h2>
      <div class="row">
        <label style="cursor:pointer"><input id="fo" type="checkbox" onchange="post('/api/room/settings',{friend_only_auto_lock:fo.checked},'已更新好友守卫设置')"> 开启「仅好友可见」自动上锁（房间出现非白名单玩家时自动归零上锁）</label>
      </div>
      <div class="row">
        <input id="fn" style="flex:1" placeholder="添加好友昵称或 usr_ID">
        <button class="btn btn-ok" onclick="addFriend()">加入白名单</button>
      </div>
    </div>
    <div class="card">
      <h2>当前房间玩家</h2>
      <table>
        <thead><tr><th>玩家昵称</th><th>User ID</th><th>状态</th><th>进房时间</th></tr></thead>
        <tbody id="playersBody"><tr><td colspan="4" style="color:var(--muted)">暂无房间玩家记录</td></tr></tbody>
      </table>
    </div>
  </section>

  <section id="view-osc" class="view">
    <div class="card">
      <h2>OSC 端口配置</h2>
      <div class="row">
        <input id="lp" value="9001" style="width:100px" title="监听端口">
        <input id="sp" value="9000" style="width:100px" title="发送端口">
        <input id="rf" value="3.0" style="width:90px" title="刷新间隔(秒)">
        <button class="btn btn-pri" onclick="startOsc()">启动 OSC</button>
        <button class="btn btn-mut" onclick="post('/api/osc/stop',{},'已停止 OSC 服务')">停止</button>
      </div>
    </div>
    <div class="card">
      <h2>实时事件日志</h2>
      <pre id="logs"></pre>
    </div>
  </section>
</main>
<div id="toast"></div>

<script>
let oscRunning = false;
function toast(msg){
  const el = document.getElementById('toast');
  el.textContent = msg;
  el.style.display = 'block';
  clearTimeout(window._t);
  window._t = setTimeout(()=>{ el.style.display = 'none'; }, 2400);
}
function showTab(id, btn){
  document.querySelectorAll('.view').forEach(v=>v.classList.remove('active'));
  document.querySelectorAll('.nav-btn').forEach(b=>b.classList.remove('active'));
  document.getElementById('view-'+id).classList.add('active');
  btn.classList.add('active');
}
async function post(url, body, okMsg){
  const r = await fetch(url,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
  const d = await r.json();
  if(!r.ok || d.ok === false){ toast('失败: ' + (d.error || '未知错误')); }
  else if(okMsg){ toast(okMsg); }
  refresh();
  return d;
}
async function unlockVault(){
  const d = await post('/api/vault/unlock',{vault_path:vp.value,passphrase:pw.value});
  if(d.ok) toast('成功解锁 ' + d.count + ' 个授权蓝图');
}
async function createDemo(){
  const bp = prompt('请输入测试 Blueprint ID (例如 avtr_demo_001):', 'avtr_demo_001');
  if(!bp) return;
  if(!pw.value){ toast('请先输入口令'); return; }
  await post('/api/vault/create-demo',{vault_path:vp.value,passphrase:pw.value,blueprint_id:bp},'已创建测试条目');
  await unlockVault();
}
async function addFriend(){
  if(!fn.value.trim()) return;
  await post('/api/friends/add',{name:fn.value.trim()},'已加入好友白名单');
  fn.value = '';
}
async function startOsc(){
  await post('/api/osc/start',{listen_port:parseInt(lp.value,10),send_port:parseInt(sp.value,10),refresh_interval:parseFloat(rf.value)},'OSC 服务已启动');
}
async function toggleOsc(){
  if(oscRunning) await post('/api/osc/stop',{},'已停止 OSC 服务');
  else await startOsc();
}
async function refresh(){
  const r = await fetch('/api/status');
  const s = await r.json();
  oscRunning = !!s.running;
  const pill = document.getElementById('pill');
  const qbtn = document.getElementById('quickOsc');
  if(s.running){
    qbtn.textContent = '停止 OSC 服务';
    qbtn.className = 'btn btn-mut';
    if(s.is_unlocked){ pill.textContent = '● 已解锁'; pill.className = 'pill unlocked'; }
    else { pill.textContent = '● 监听中 :' + s.listen_port; pill.className = 'pill on'; }
  } else {
    qbtn.textContent = '启动 OSC 服务';
    qbtn.className = 'btn btn-pri';
    pill.textContent = '● OSC 未启动';
    pill.className = 'pill';
  }
  const pct = Math.round(s.progress * 100);
  document.getElementById('mState').textContent = s.is_unlocked ? '已解锁' : (s.locked_by_friend_guard ? '好友守卫上锁' : '已锁定');
  document.getElementById('mBp').textContent = s.blueprints.length;
  document.getElementById('mFriend').textContent = s.friends.count;
  const modeTag = s.active_sync_mode === 'async20' ? '20-bit 异步 TDM' : '64-bit 同步直传';
  const saltTag = s.active_avtr_salted ? ' · avtr_加盐' : '';
  document.getElementById('progText').textContent = '解密进度: ' + pct + '% | 协议: ' + modeTag + saltTag + ' | 当前蓝图: ' + (s.active_blueprint || '-');
  document.getElementById('bar').style.width = pct + '%';
  document.getElementById('fo').checked = s.friend_only_auto_lock;
  const sel = document.getElementById('bpSel');
  const prevSig = sel.dataset.sig || '';
  const nextSig = s.blueprints.join('|');
  if(prevSig !== nextSig){
    sel.dataset.sig = nextSig;
    const meta = s.blueprint_meta || {};
    sel.innerHTML = s.blueprints.length
      ? s.blueprints.map(b=>{
          const m = meta[b] || {};
          const badge = m.sync_mode === 'async20' ? '20-bit' : '64-bit';
          return `<option value="${b}">${b} [${badge}]</option>`;
        }).join('')
      : '<option value="">(请先解锁密钥)</option>';
  }
  const tbody = document.getElementById('playersBody');
  tbody.innerHTML = s.room_players.length
    ? s.room_players.map(p=>`<tr><td>${p.display_name}</td><td>${p.user_id||'-'}</td><td><span class="tag ${p.is_friend?'tag-ok':'tag-warn'}">${p.is_friend?'好友':'陌生人'}</span></td><td>${p.joined_utc||'-'}</td></tr>`).join('')
    : '<tr><td colspan="4" style="color:var(--muted)">暂无房间玩家记录</td></tr>';
  document.getElementById('logs').textContent = s.logs.map(l=>`[${l.time}] ${l.message}`).join('\n');
}
setInterval(refresh, 1000);
refresh();
</script>
</body>
</html>
"""


def create_web_server(controller: CompanionController, host: str = "127.0.0.1", port: int = 18765) -> ThreadingHTTPServer:
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
            return

        def _send_json(self, code: int, obj: dict[str, Any]) -> None:
            raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def _read_json(self) -> dict[str, Any]:
            length = int(self.headers.get("Content-Length", "0") or "0")
            raw = self.rfile.read(length) if length > 0 else b"{}"
            return json.loads(raw.decode("utf-8") or "{}")

        def do_GET(self) -> None:
            if self.path == "/":
                raw = WEB_DASHBOARD_HTML.encode("utf-8")
                self.send_response(HTTPStatus.OK)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)
            elif self.path == "/api/status":
                self._send_json(HTTPStatus.OK, controller.get_status())
            elif self.path == "/api/friends":
                self._send_json(HTTPStatus.OK, controller.friends.snapshot())
            else:
                self._send_json(HTTPStatus.NOT_FOUND, {"error": "not found"})

        def do_POST(self) -> None:
            try:
                body = self._read_json()
                if self.path == "/api/vault/create-demo":
                    res = controller.create_demo_entry(
                        body.get("vault_path", controller.vault_path),
                        body["passphrase"],
                        body["blueprint_id"],
                        body.get("param_prefix", "OAS_K_"),
                        iterations=int(body.get("iterations", osc.PBKDF2_ITERATIONS)),
                        sync_mode=str(body.get("sync_mode", "sync64")),
                        avtr_salted=bool(body.get("avtr_salted", False)),
                    )
                elif self.path == "/api/vault/unlock":
                    res = controller.unlock_vault(body.get("vault_path", controller.vault_path), body["passphrase"])
                elif self.path == "/api/osc/start":
                    res = controller.start_osc(body.get("listen_port"), body.get("send_port"), body.get("refresh_interval"))
                elif self.path == "/api/osc/stop":
                    res = controller.stop_osc()
                elif self.path == "/api/osc/unlock":
                    res = controller.manual_unlock(body["blueprint_id"])
                elif self.path == "/api/osc/lock":
                    res = controller.manual_lock()
                elif self.path == "/api/friends/add":
                    dname = str(body.get("display_name") or "").strip()
                    uid = str(body.get("user_id") or "").strip()
                    single = str(body.get("name") or "").strip()
                    if single:
                        if single.startswith("usr_"):
                            uid = uid or single
                        else:
                            dname = dname or single
                    controller.friends.add_friend(display_name=dname, user_id=uid)
                    res = {"ok": True, "friends": controller.friends.snapshot()}
                elif self.path == "/api/friends/remove":
                    dname = str(body.get("display_name") or "").strip()
                    uid = str(body.get("user_id") or "").strip()
                    single = str(body.get("name") or "").strip()
                    if single:
                        if single.startswith("usr_"):
                            uid = uid or single
                        else:
                            dname = dname or single
                    controller.friends.remove_friend(display_name=dname, user_id=uid)
                    res = {"ok": True, "friends": controller.friends.snapshot()}
                elif self.path == "/api/friends/import-vrc-json":
                    added = controller.friends.import_vrchat_friends_json(body["items"])
                    res = {"ok": True, "added": added, "friends": controller.friends.snapshot()}
                elif self.path == "/api/room/settings":
                    res = controller.update_room_settings(
                        friend_only_auto_lock=body.get("friend_only_auto_lock"),
                        vrc_log_dir=body.get("vrc_log_dir"),
                    )
                else:
                    self._send_json(HTTPStatus.NOT_FOUND, {"error": "unknown endpoint"})
                    return
                self._send_json(HTTPStatus.OK, res)
            except Exception as exc:
                self._send_json(HTTPStatus.BAD_REQUEST, {"ok": False, "error": str(exc)})

    return ThreadingHTTPServer((host, port), Handler)


def _open_web_app_window(url: str) -> None:
    """On Windows, prefer frameless Edge/Chrome --app window; fallback to default browser."""
    if sys.platform == "win32":
        for candidate in (
            shutil.which("msedge"),
            shutil.which("chrome"),
            r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        ):
            if candidate and os.path.isfile(candidate):
                try:
                    subprocess.Popen([candidate, f"--app={url}", "--window-size=1040,700"])
                    return
                except OSError:
                    pass
    webbrowser.open(url)


def main(argv: list[str] | None = None) -> int:
    default_vault = resolve_default_vault_path()
    default_friends = resolve_default_friends_path(default_vault)

    p = argparse.ArgumentParser(prog="oas_osc_ui", description="OpenAvatarShield 1.0 OSC Local Key Unlock UI")
    p.add_argument("--vault", type=str, default=default_vault)
    p.add_argument("--friends", type=str, default=default_friends)
    p.add_argument("--listen-port", type=int, default=9001)
    p.add_argument("--send-port", type=int, default=9000)
    p.add_argument("--ui", choices=("auto", "ctk", "web", "tk"), default="auto", help="UI backend (default: auto)")
    p.add_argument("--web", action="store_true", help="Alias for --ui web")
    p.add_argument("--web-port", type=int, default=18765)
    p.add_argument("--no-browser", action="store_true")
    args = p.parse_args(argv)

    ctrl = CompanionController(
        vault_path=args.vault,
        friends_path=args.friends,
        listen_port=args.listen_port,
        send_port=args.send_port,
    )

    mode = "web" if args.web else args.ui
    if mode == "auto":
        try:
            import customtkinter  # noqa: F401
            mode = "ctk"
        except Exception:
            mode = "web"

    if mode == "ctk":
        run_ctk_gui(ctrl)
        return 0
    if mode == "tk":
        run_tk_gui(ctrl)
        return 0

    srv = create_web_server(ctrl, host="127.0.0.1", port=args.web_port)
    url = f"http://127.0.0.1:{srv.server_address[1]}/"
    print(f"[OpenAvatarShield UI] Serving localhost dashboard at {url}", flush=True)
    if not args.no_browser:
        _open_web_app_window(url)
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        ctrl.stop_osc()
        srv.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
