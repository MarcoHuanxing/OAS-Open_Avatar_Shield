#!/usr/bin/env python3
"""
OpenAvatarShield v0.3 Desktop GUI (MIT License)
Zero external dependencies — pure Python 3 stdlib!

Default on Windows: Crisp HiDPI dark-mode native tkinter/ttk desktop window.
Fallback (--web or headless Linux without Tk): 127.0.0.1 local web dashboard.
"""

from __future__ import annotations

import argparse
import json
import os
import secrets
import sys
import threading
import webbrowser
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import oas_osc_companion as osc  # noqa: E402


# ---------------------------------------------------------------------------
# UI-Agnostic Controller (Shared by Native Windows tkinter GUI & Web Fallback)
# ---------------------------------------------------------------------------
class CompanionController:
    def __init__(
        self,
        *,
        vault_path: str = "OpenAvatarShieldVault/vault.oas.json",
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
    ) -> dict[str, Any]:
        limbs = [secrets.randbelow(128) for _ in range(8)]
        if not any(limbs):
            limbs[0] = 1
        out = osc.save_vault_entry(vault_path, passphrase, blueprint_id, limbs, param_prefix, iterations=iterations)
        self.vault_path = str(out)
        return {"ok": True, "vault_path": str(out), "blueprint_id": blueprint_id, "param_prefix": param_prefix}

    def unlock_vault(self, vault_path: str, passphrase: str) -> dict[str, Any]:
        clean_path = str(vault_path).strip().strip('"').strip("'")
        loaded, failed_bps, legacy_bps = osc.load_decrypted_vault_detailed(clean_path, passphrase)
        with self._lock:
            self.vault_path = clean_path
            self.keys = loaded
            if self.daemon is not None:
                self.daemon.keys_by_blueprint = loaded
        return {
            "ok": True,
            "blueprints": sorted(loaded.keys()),
            "count": len(loaded),
            "skipped": failed_bps,
            "legacy": legacy_bps,
        }

    def start_osc(self, listen_port: int | None = None, send_port: int | None = None, refresh_interval: float | None = None) -> dict[str, Any]:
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
            raise RuntimeError("OSC service is not running. Click Start OSC first.")
        ok = d.unlock_blueprint(blueprint_id.strip(), bypass_friend_guard=False)
        return {"ok": ok, "unlocked": d.is_unlocked, "progress": d.current_progress}

    def manual_lock(self) -> dict[str, Any]:
        with self._lock:
            d = self.daemon
        if d is None:
            return {"ok": True, "unlocked": False, "progress": 0.0}
        d.lock_current(reason="manual UI lock")
        return {"ok": True, "unlocked": False, "progress": 0.0}

    def update_room_settings(self, *, friend_only_auto_lock: bool | None = None, vrc_log_dir: str | None = None) -> dict[str, Any]:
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
                "listen_port": self.bound_listen_port if running else self.listen_port,
                "send_port": self.send_port,
                "refresh_interval": self.refresh_interval,
                "active_blueprint": d.active_blueprint if d else None,
                "active_prefix": d.active_prefix if d else None,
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
# Mode 1 (Default on Windows): Native Dark-Mode tkinter / ttk Desktop GUI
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
    root.title("OpenAvatarShield v0.3 — VRChat OSC 双对称解密助手")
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

    # Top Header Banner
    header = ttk.Frame(root, style="Card.TFrame", padding=14)
    header.pack(fill="x", padx=12, pady=(12, 6))
    ttk.Label(header, text="OpenAvatarShield v0.3 · OSC 双对称加密助手", style="Card.TLabel", font=(font_family, 13, "bold")).pack(side="left")
    status_pill = tk.Label(header, text="● 未启动 OSC", bg="#334155", fg=MUTED, padx=10, pady=3, font=(font_family, 9, "bold"))
    status_pill.pack(side="right")

    nb = ttk.Notebook(root)
    nb.pack(fill="both", expand=True, padx=12, pady=6)

    # ---- Tab 1: Main Control & Vault ----
    tab_main = ttk.Frame(nb, padding=10)
    nb.add(tab_main, text="  主控台 · 密钥与进度  ")

    vault_card = ttk.Frame(tab_main, style="Card.TFrame", padding=12)
    vault_card.pack(fill="x", pady=(0, 10))
    ttk.Label(vault_card, text="1. 本地加密密钥库 (vault.oas.json · 绝不入 .vrca)", style="Card.TLabel", font=(font_family, 10, "bold")).grid(row=0, column=0, columnspan=4, sticky="w", pady=(0, 8))

    vault_var = tk.StringVar(value=controller.vault_path)
    pass_var = tk.StringVar(value="")

    ttk.Label(vault_card, text="密钥库路径:", style="Card.TLabel").grid(row=1, column=0, sticky="w", padx=(0, 6))
    tk.Entry(vault_card, textvariable=vault_var, bg="#0b1220", fg=FG, insertbackground=FG, width=56).grid(row=1, column=1, sticky="ew", padx=4)

    def browse_vault() -> None:
        p = filedialog.askopenfilename(title="选择 vault.oas.json", filetypes=[("OAS Vault", "*.json"), ("All", "*.*")])
        if p:
            vault_var.set(p)

    tk.Button(vault_card, text="浏览...", command=browse_vault, bg="#334155", fg=FG, relief="flat", padx=10).grid(row=1, column=2, padx=4)

    ttk.Label(vault_card, text="解密口令:", style="Card.TLabel").grid(row=2, column=0, sticky="w", padx=(0, 6), pady=(8, 0))
    pass_row = ttk.Frame(vault_card, style="Card.TFrame")
    pass_row.grid(row=2, column=1, sticky="w", padx=4, pady=(8, 0))
    pass_entry = tk.Entry(pass_row, textvariable=pass_var, show="*", bg="#0b1220", fg=FG, insertbackground=FG, width=28)
    pass_entry.pack(side="left")
    show_pass_var = tk.BooleanVar(value=False)

    def toggle_show_pass() -> None:
        pass_entry.configure(show="" if show_pass_var.get() else "*")

    tk.Checkbutton(
        pass_row,
        text="显示口令",
        variable=show_pass_var,
        command=toggle_show_pass,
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
            msg = f"成功加载 {res['count']} 个授权蓝图！"
            if res.get("skipped"):
                msg += f"\n\n注：已跳过 {len(res['skipped'])} 条使用旧口令的历史记录（{', '.join(res['skipped'][:3])}）。"
            if res.get("legacy"):
                msg += "\n\n注：检测到旧版 Mono SHA-1 兼容条目并已自动解锁，下次使用新版插件重新构建后将自动升级为纯 PBKDF2-SHA256。"
            messagebox.showinfo("密钥库已解锁", msg)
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

    # Action & Progress Card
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

    def do_unlock_avatar() -> None:
        bp = bp_var.get().strip()
        if not bp:
            messagebox.showwarning("提示", "请先解锁密钥库并选择一个授权蓝图。")
            return
        threading.Thread(target=lambda: _safe_call(lambda: controller.manual_unlock(bp)), daemon=True).start()

    def do_lock_avatar() -> None:
        threading.Thread(target=lambda: _safe_call(controller.manual_lock), daemon=True).start()

    def _safe_call(fn) -> None:
        try:
            fn()
        except Exception as exc:
            root.after(0, lambda: messagebox.showerror("操作失败", str(exc)))

    act_row = ttk.Frame(ctrl_card, style="Card.TFrame")
    act_row.pack(fill="x")
    tk.Button(act_row, text="一键解锁 (发送 56-bit 密钥 + 进度条)", command=do_unlock_avatar, bg=GREEN, fg="#052e16", relief="flat", padx=16, pady=8, font=(font_family, 10, "bold")).pack(side="left", padx=(0, 10))
    tk.Button(act_row, text="一键上锁 (归零隐藏 / 切回替代模型)", command=do_lock_avatar, bg=RED, fg="white", relief="flat", padx=16, pady=8, font=(font_family, 10, "bold")).pack(side="left")

    # ---- Tab 2: Friend Visibility (isFriend Guard) ----
    tab_friends = ttk.Frame(nb, padding=10)
    nb.add(tab_friends, text="  好友可见 (isFriend 守卫)  ")

    fg_card = ttk.Frame(tab_friends, style="Card.TFrame", padding=12)
    fg_card.pack(fill="x", pady=(0, 8))
    friend_auto_var = tk.BooleanVar(value=controller.friend_only_auto_lock)

    def on_toggle_friend_auto() -> None:
        controller.update_room_settings(friend_only_auto_lock=friend_auto_var.get())

    tk.Checkbutton(
        fg_card,
        text="开启「仅好友可见」自动上锁（检测到房间内存在非白名单/非 isFriend 玩家时自动发送归零锁）",
        variable=friend_auto_var,
        command=on_toggle_friend_auto,
        bg=CARD, fg=FG, selectcolor="#0b1220", activebackground=CARD, activeforeground=FG,
    ).pack(anchor="w")
    ttk.Label(
        fg_card,
        text="说明：VRChat 原生 Animator 无 IsFriend 参数，本守卫通过本地 output_log_*.txt 监听进出房 + 本地白名单 / VRChat REST API isFriend 字段实现。",
        style="Muted.TLabel",
    ).pack(anchor="w", pady=(4, 6))

    log_dir_var = tk.StringVar(value=str(controller.watcher.log_dir or ""))
    ld_row = ttk.Frame(fg_card, style="Card.TFrame")
    ld_row.pack(fill="x")
    ttk.Label(ld_row, text="VRChat 日志目录:", style="Card.TLabel").pack(side="left", padx=(0, 6))
    tk.Entry(ld_row, textvariable=log_dir_var, bg="#0b1220", fg=FG, insertbackground=FG).pack(side="left", fill="x", expand=True, padx=4)

    def browse_log_dir() -> None:
        d = filedialog.askdirectory(title="选择 VRChat LocalLow 日志目录")
        if d:
            log_dir_var.set(d)
            controller.update_room_settings(vrc_log_dir=d)

    tk.Button(ld_row, text="选择目录", command=browse_log_dir, bg="#334155", fg=FG, relief="flat", padx=8).pack(side="left")

    # Whitelist actions
    wl_row = ttk.Frame(tab_friends, style="Card.TFrame", padding=10)
    wl_row.pack(fill="x", pady=(0, 8))
    add_name_var = tk.StringVar()
    ttk.Label(wl_row, text="添加好友 (昵称或 usr_ID):", style="Card.TLabel").pack(side="left", padx=(0, 6))
    tk.Entry(wl_row, textvariable=add_name_var, bg="#0b1220", fg=FG, insertbackground=FG, width=26).pack(side="left", padx=4)

    def do_add_friend() -> None:
        val = add_name_var.get().strip()
        if not val:
            return
        if val.startswith("usr_"):
            controller.friends.add_friend(user_id=val)
        else:
            controller.friends.add_friend(display_name=val)
        add_name_var.set("")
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

    def do_sync_vrc_api() -> None:
        cookie = simpledialog.askstring("VRChat API 同步 (可选)", "输入 VRChat auth Cookie（仅本次请求，不保存）:", show="*", parent=root)
        if not cookie:
            return
        try:
            n = controller.friends.fetch_vrchat_friends_api(cookie)
            messagebox.showinfo("同步成功", f"已从 VRChat REST API 拉取 {n} 位好友。")
        except Exception as exc:
            messagebox.showerror("同步失败", str(exc))

    tk.Button(wl_row, text="加入白名单", command=do_add_friend, bg=GREEN, fg="#052e16", relief="flat", padx=10).pack(side="left", padx=4)
    tk.Button(wl_row, text="导入 VRC 好友 JSON", command=do_import_vrc_json, bg="#334155", fg=FG, relief="flat", padx=10).pack(side="left", padx=4)
    tk.Button(wl_row, text="拉取 VRC API", command=do_sync_vrc_api, bg="#475569", fg=FG, relief="flat", padx=10).pack(side="left", padx=4)

    # Room Players Treeview
    tree = ttk.Treeview(tab_friends, columns=("name", "uid", "status", "time"), show="headings", height=12)
    tree.heading("name", text="玩家昵称")
    tree.heading("uid", text="User ID")
    tree.heading("status", text="isFriend 状态")
    tree.heading("time", text="进房时间")
    tree.column("name", width=240)
    tree.column("uid", width=260)
    tree.column("status", width=140)
    tree.column("time", width=100)
    tree.pack(fill="both", expand=True)

    # ---- Tab 3: OSC Config & Live Log Console ----
    tab_osc = ttk.Frame(nb, padding=10)
    nb.add(tab_osc, text="  OSC 端口与实时日志  ")

    port_card = ttk.Frame(tab_osc, style="Card.TFrame", padding=12)
    port_card.pack(fill="x", pady=(0, 8))
    lp_var = tk.StringVar(value=str(controller.listen_port))
    sp_var = tk.StringVar(value=str(controller.send_port))
    rf_var = tk.StringVar(value=str(controller.refresh_interval))

    ttk.Label(port_card, text="监听端口 (VRC Out):", style="Card.TLabel").pack(side="left", padx=(0, 4))
    tk.Entry(port_card, textvariable=lp_var, width=8, bg="#0b1220", fg=FG, insertbackground=FG).pack(side="left", padx=(0, 12))
    ttk.Label(port_card, text="发送端口 (VRC In):", style="Card.TLabel").pack(side="left", padx=(0, 4))
    tk.Entry(port_card, textvariable=sp_var, width=8, bg="#0b1220", fg=FG, insertbackground=FG).pack(side="left", padx=(0, 12))
    ttk.Label(port_card, text="刷新间隔(秒):", style="Card.TLabel").pack(side="left", padx=(0, 4))
    tk.Entry(port_card, textvariable=rf_var, width=6, bg="#0b1220", fg=FG, insertbackground=FG).pack(side="left", padx=(0, 12))

    def do_start_osc() -> None:
        try:
            controller.start_osc(int(lp_var.get()), int(sp_var.get()), float(rf_var.get()))
        except Exception as exc:
            messagebox.showerror("启动失败", str(exc))

    def do_stop_osc() -> None:
        controller.stop_osc()

    tk.Button(port_card, text="启动 OSC 服务", command=do_start_osc, bg=ACCENT, fg="#0f172a", relief="flat", padx=12, font=(font_family, 9, "bold")).pack(side="left", padx=4)
    tk.Button(port_card, text="停止", command=do_stop_osc, bg="#475569", fg=FG, relief="flat", padx=10).pack(side="left", padx=4)

    log_box = tk.Text(tab_osc, bg="#0b1220", fg="#cbd5e1", font=("Consolas", 9), state="disabled", relief="flat")
    log_box.pack(fill="both", expand=True)

    last_log_count = [0]

    def poll_ui() -> None:
        st = controller.get_status()
        if st["running"]:
            if st["is_unlocked"]:
                status_pill.configure(text=f"● 已解锁 ({st['active_blueprint'] or '-'})", bg="#064e3b", fg="#6ee7b7")
            else:
                status_pill.configure(text=f"● 运行中 · 已锁定 (:{st['listen_port']})", bg="#1e3a5f", fg=ACCENT)
        else:
            status_pill.configure(text="● 未启动 OSC", bg="#334155", fg=MUTED)

        prog_pct = st["progress"] * 100.0
        prog_var.set(prog_pct)
        state_str = "已解锁" if st["is_unlocked"] else ("好友守卫已上锁" if st["locked_by_friend_guard"] else "已锁定")
        prog_label.configure(text=f"当前状态: {state_str} ({prog_pct:.0f}%) | 已授权蓝图: {len(st['blueprints'])} | 白名单好友: {st['friends']['count']}")

        # Update room players table
        for item in tree.get_children():
            tree.delete(item)
        for p in st["room_players"]:
            badge = "好友 (isFriend)" if p["is_friend"] else "陌生人 (非白名单)"
            tree.insert("", "end", values=(p["display_name"], p.get("user_id", ""), badge, p.get("joined_utc", "")))

        # Append logs if changed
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

    def on_close() -> None:
        controller.stop_osc()
        root.destroy()

    root.protocol("WM_DELETE_WINDOW", on_close)
    root.after(200, poll_ui)
    root.mainloop()


# ---------------------------------------------------------------------------
# Mode 2 (Fallback / --web / Headless Test): 127.0.0.1 Local Web Dashboard
# ---------------------------------------------------------------------------
WEB_DASHBOARD_HTML = """<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<title>OpenAvatarShield v0.3 OSC Companion</title>
<style>
  body { margin:0; font-family: system-ui, -apple-system, "Microsoft YaHei", sans-serif; background:#0f172a; color:#e2e8f0; }
  .wrap { max-width: 980px; margin: 24px auto; padding: 0 16px; }
  .card { background:#1e293b; border:1px solid #334155; border-radius:12px; padding:16px; margin-bottom:14px; }
  h1 { margin:0 0 8px; font-size:20px; color:#38bdf8; }
  .row { display:flex; gap:8px; flex-wrap:wrap; align-items:center; margin:8px 0; }
  input, select { background:#0b1220; color:#e2e8f0; border:1px solid #475569; border-radius:6px; padding:7px 10px; }
  button { border:none; border-radius:6px; padding:8px 14px; cursor:pointer; font-weight:600; }
  .btn-ok { background:#10b981; color:#052e16; }
  .btn-err { background:#ef4444; color:#fff; }
  .btn-pri { background:#38bdf8; color:#0f172a; }
  .bar-bg { width:100%; height:18px; background:#0b1220; border-radius:9px; overflow:hidden; margin:8px 0; }
  .bar-fill { height:100%; width:0%; background:linear-gradient(90deg,#38bdf8,#10b981); transition:width 0.2s; }
  pre { background:#0b1220; padding:10px; border-radius:8px; height:180px; overflow:auto; font-size:12px; }
</style>
</head>
<body>
<div class="wrap">
  <div class="card">
    <h1>OpenAvatarShield v0.3 · OSC 双对称加密伴侣 (Web 模式)</h1>
    <div id="pill">状态加载中...</div>
    <div class="bar-bg"><div id="bar" class="bar-fill"></div></div>
    <div class="row">
      <select id="bpSel"></select>
      <button class="btn-ok" onclick="post('/api/osc/unlock',{blueprint_id:bpSel.value})">一键解锁</button>
      <button class="btn-err" onclick="post('/api/osc/lock',{})">一键上锁</button>
      <button class="btn-pri" onclick="post('/api/osc/start',{})">启动 OSC</button>
    </div>
  </div>
  <div class="card">
    <div class="row">
      <input id="vp" value="OpenAvatarShieldVault/vault.oas.json" style="flex:1">
      <input id="pw" type="password" placeholder="密钥库口令">
      <button class="btn-pri" onclick="post('/api/vault/unlock',{vault_path:vp.value,passphrase:pw.value})">解锁密钥库</button>
    </div>
    <div class="row">
      <label><input id="fo" type="checkbox" onchange="post('/api/room/settings',{friend_only_auto_lock:fo.checked})"> 仅好友可见 (isFriend 自动上锁)</label>
      <input id="fn" placeholder="添加好友昵称或 usr_ID">
      <button class="btn-ok" onclick="post('/api/friends/add',{name:fn.value})">加入白名单</button>
    </div>
    <pre id="logs"></pre>
  </div>
</div>
<script>
async function post(url, body){
  await fetch(url,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
  refresh();
}
async function refresh(){
  const r = await fetch('/api/status'); const s = await r.json();
  document.getElementById('pill').textContent = (s.running?'OSC 运行中':'未启动') + ' | ' + (s.is_unlocked?'已解锁':'已锁定') + ' | 进度 ' + Math.round(s.progress*100) + '% | 好友数 ' + s.friends.count;
  document.getElementById('bar').style.width = Math.round(s.progress*100) + '%';
  document.getElementById('fo').checked = s.friend_only_auto_lock;
  const sel = document.getElementById('bpSel');
  if(sel.options.length !== s.blueprints.length){
    sel.innerHTML = s.blueprints.map(b=>`<option value="${b}">${b}</option>`).join('');
  }
  document.getElementById('logs').textContent = s.logs.map(l=>`[${l.time}] ${l.message}`).join('\n');
}
setInterval(refresh, 1000); refresh();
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
                    val = str(body.get("name") or body.get("user_id") or "").strip()
                    if val.startswith("usr_"):
                        controller.friends.add_friend(user_id=val)
                    else:
                        controller.friends.add_friend(display_name=val)
                    res = {"ok": True, "friends": controller.friends.snapshot()}
                elif self.path == "/api/friends/remove":
                    val = str(body.get("name") or body.get("user_id") or "").strip()
                    if val.startswith("usr_"):
                        controller.friends.remove_friend(user_id=val)
                    else:
                        controller.friends.remove_friend(display_name=val)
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


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(prog="oas_osc_ui", description="OpenAvatarShield v0.3 Desktop GUI")
    p.add_argument("--vault", type=str, default="OpenAvatarShieldVault/vault.oas.json")
    p.add_argument("--friends", type=str, default="OpenAvatarShieldVault/friends.oas.json")
    p.add_argument("--listen-port", type=int, default=9001)
    p.add_argument("--send-port", type=int, default=9000)
    p.add_argument("--web", action="store_true", help="Force localhost Web UI instead of native tkinter window")
    p.add_argument("--web-port", type=int, default=18765)
    p.add_argument("--no-browser", action="store_true")
    args = p.parse_args(argv)

    ctrl = CompanionController(
        vault_path=args.vault,
        friends_path=args.friends,
        listen_port=args.listen_port,
        send_port=args.send_port,
    )

    use_web = args.web
    if not use_web:
        try:
            import tkinter  # noqa: F401
        except Exception:
            use_web = True

    if not use_web:
        run_tk_gui(ctrl)
        return 0

    srv = create_web_server(ctrl, host="127.0.0.1", port=args.web_port)
    url = f"http://127.0.0.1:{srv.server_address[1]}/"
    print(f"[OpenAvatarShield UI] Serving localhost dashboard at {url}", flush=True)
    if not args.no_browser:
        webbrowser.open(url)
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
