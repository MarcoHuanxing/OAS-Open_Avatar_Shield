#!/usr/bin/env python3
"""
OpenAvatarShield 1.0 OSC Companion Core (MIT License)
Zero external dependencies — pure Python 3 stdlib!

Features:
  - Loads per-avatar standalone .oas.json files from a folder (or a single .oas.json file)
    encrypted with PBKDF2-HMAC-SHA256 + HMAC-SHA256-CTR + Encrypt-then-MAC
  - Auto-detects the currently worn VRChat avtr_ via UDP 9001 (/avatar/change),
    VRChat output_log_*.txt, and local OSC avatar cache on startup
  - Dynamically switches between 20-bit Async TDM (2 Floats + 4 Bools) and 64-bit Sync Direct (8 Floats)
    according to each avatar's key file metadata
  - Continuous background key carousel + immediate re-broadcast on OnPlayerJoined for late-joiners
  - FriendRegistry + VrcLogRoomWatcher optional friend-only auto-lock
"""

from __future__ import annotations

import argparse
import base64
import getpass
import hashlib
import hmac
import json
import os
import re
import secrets
import socket
import struct
import sys
import threading
import time
import urllib.error
import urllib.request
from collections import deque
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable

PBKDF2_ITERATIONS = 200_000
CIPHER_SUITE_ID = "PBKDF2-HMAC-SHA256+HMAC-SHA256-CTR+EtM"


# ---------------------------------------------------------------------------
# Minimal RFC-compliant OSC 1.0 UDP Codec (Zero Dependencies)
# ---------------------------------------------------------------------------
def _pad_osc_str(s: str) -> bytes:
    raw = s.encode("utf-8") + b"\x00"
    rem = len(raw) % 4
    return raw + (b"\x00" * ((4 - rem) % 4))


def _read_osc_str(buf: bytes, offset: int) -> tuple[str, int]:
    end = buf.index(b"\x00", offset)
    s = buf[offset:end].decode("utf-8", errors="replace")
    next_off = (end + 4) & ~3
    return s, next_off


def encode_osc_message(address: str, *args: Any) -> bytes:
    type_tags = [","]
    payload = bytearray()
    for arg in args:
        if isinstance(arg, bool):
            type_tags.append("T" if arg else "F")
        elif isinstance(arg, int):
            type_tags.append("i")
            payload.extend(struct.pack(">i", arg))
        elif isinstance(arg, float):
            type_tags.append("f")
            payload.extend(struct.pack(">f", arg))
        elif isinstance(arg, str):
            type_tags.append("s")
            payload.extend(_pad_osc_str(arg))
        else:
            raise TypeError(f"Unsupported OSC argument type: {type(arg)!r}")
    return _pad_osc_str(address) + _pad_osc_str("".join(type_tags)) + bytes(payload)


def decode_osc_packet(data: bytes) -> list[tuple[str, list[Any]]]:
    if not data:
        return []
    if data.startswith(b"#bundle\x00"):
        messages: list[tuple[str, list[Any]]] = []
        off = 16
        while off + 4 <= len(data):
            size = struct.unpack(">i", data[off : off + 4])[0]
            off += 4
            if size <= 0 or off + size > len(data):
                break
            messages.extend(decode_osc_packet(data[off : off + size]))
            off += size
        return messages

    address, off = _read_osc_str(data, 0)
    if off >= len(data):
        return [(address, [])]
    tags, off = _read_osc_str(data, off)
    if not tags.startswith(","):
        return [(address, [])]

    args: list[Any] = []
    for tag in tags[1:]:
        if tag == "f" and off + 4 <= len(data):
            args.append(struct.unpack(">f", data[off : off + 4])[0])
            off += 4
        elif tag == "i" and off + 4 <= len(data):
            args.append(struct.unpack(">i", data[off : off + 4])[0])
            off += 4
        elif tag == "s" and off < len(data):
            val, off = _read_osc_str(data, off)
            args.append(val)
        elif tag == "T":
            args.append(True)
        elif tag == "F":
            args.append(False)
    return [(address, args)]


# ---------------------------------------------------------------------------
# Outer Symmetric Authenticated Vault (Bit-Exact Mirror of Editor/VaultCrypto.cs)
# ---------------------------------------------------------------------------
def _derive_master_key(
    passphrase: str,
    salt: bytes,
    iterations: int = PBKDF2_ITERATIONS,
    hash_name: str = "sha256",
) -> tuple[bytes, bytes]:
    master = hashlib.pbkdf2_hmac(hash_name, passphrase.encode("utf-8"), salt, iterations, dklen=64)
    return master[:32], master[32:64]


def _hmac_sha256_ctr_xor(enc_key: bytes, nonce16: bytes, data: bytes) -> bytes:
    out = bytearray(len(data))
    offset = 0
    ctr = 0
    while offset < len(data):
        ks = hmac.new(enc_key, nonce16 + struct.pack(">I", ctr), hashlib.sha256).digest()
        chunk = min(len(ks), len(data) - offset)
        for i in range(chunk):
            out[offset + i] = data[offset + i] ^ ks[i]
        offset += chunk
        ctr += 1
    return bytes(out)


def _compute_entry_mac(
    mac_key: bytes,
    blueprint_id: str,
    param_prefix: str,
    salt: bytes,
    nonce: bytes,
    ciphertext: bytes,
) -> bytes:
    aad = f"OAS_VAULT_V1|{blueprint_id}|{param_prefix}".encode("utf-8")
    return hmac.new(mac_key, aad + salt + nonce + ciphertext, hashlib.sha256).digest()


def derive_blueprint_salted_limbs(raw_limbs: list[int], blueprint_id: str) -> list[int]:
    """Bit-exact Python mirror of XteaCipher.DeriveBlueprintSaltedLimbs (HMAC-SHA256)."""
    if len(raw_limbs) != 8:
        raise ValueError("raw_limbs must contain exactly 8 7-bit integers.")
    key_bytes = bytes(int(x) & 0x7F for x in raw_limbs)
    msg_bytes = f"OAS_AVTR_SALT_V1|{blueprint_id.strip()}".encode("utf-8")
    digest = hmac.new(key_bytes, msg_bytes, hashlib.sha256).digest()
    derived = [digest[i] & 0x7F for i in range(8)]
    if not any(derived):
        derived[0] = 1
    return derived


def encrypt_vault_entry(
    passphrase: str,
    blueprint_id: str,
    limbs: list[int],
    param_prefix: str = "OAS_K_",
    iterations: int = PBKDF2_ITERATIONS,
    sync_mode: str = "sync64",
    avtr_salted: bool = False,
) -> dict[str, Any]:
    if len(limbs) != 8 or any(not (0 <= x <= 127) for x in limbs):
        raise ValueError("limbs must be 8 integers in [0..127]")
    bp = blueprint_id.strip()
    prefix = param_prefix.strip()
    mode = "async20" if str(sync_mode).strip().lower() == "async20" else "sync64"
    salt = secrets.token_bytes(16)
    nonce = secrets.token_bytes(16)
    enc_key, mac_key = _derive_master_key(passphrase, salt, iterations)

    payload_obj: dict[str, Any] = {"blueprint_id": bp, "limbs": list(limbs), "param_prefix": prefix}
    if mode == "async20":
        payload_obj["sync_mode"] = "async20"
    if avtr_salted:
        payload_obj["avtr_salted"] = True
    plaintext = json.dumps(payload_obj, separators=(",", ":")).encode("utf-8")
    ciphertext = _hmac_sha256_ctr_xor(enc_key, nonce, plaintext)
    mac = _compute_entry_mac(mac_key, bp, prefix, salt, nonce, ciphertext)

    res: dict[str, Any] = {
        "salt_b64": base64.b64encode(salt).decode("ascii"),
        "nonce_b64": base64.b64encode(nonce).decode("ascii"),
        "ciphertext_b64": base64.b64encode(ciphertext).decode("ascii"),
        "mac_b64": base64.b64encode(mac).decode("ascii"),
        "param_prefix": prefix,
        "updated_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }
    if mode == "async20":
        res["sync_mode"] = "async20"
    if avtr_salted:
        res["avtr_salted"] = True
    return res


def decrypt_vault_entry(
    passphrase: str,
    blueprint_id: str,
    entry: dict[str, str],
    iterations: int = PBKDF2_ITERATIONS,
) -> dict[str, Any]:
    bp = blueprint_id.strip()
    prefix = entry["param_prefix"]
    salt = base64.b64decode(entry["salt_b64"])
    nonce = base64.b64decode(entry["nonce_b64"])
    ciphertext = base64.b64decode(entry["ciphertext_b64"])
    expected_mac = base64.b64decode(entry["mac_b64"])

    enc_key, mac_key = _derive_master_key(passphrase, salt, iterations, hash_name="sha256")
    actual_mac = _compute_entry_mac(mac_key, bp, prefix, salt, nonce, ciphertext)
    if not hmac.compare_digest(actual_mac, expected_mac):
        raise ValueError("Vault MAC verification failed (wrong passphrase or tampered vault).")

    plaintext = _hmac_sha256_ctr_xor(enc_key, nonce, ciphertext)
    obj = json.loads(plaintext.decode("utf-8"))
    if obj.get("blueprint_id") != bp:
        raise ValueError("Decrypted blueprint_id mismatch.")
    limbs = obj.get("limbs")
    if not isinstance(limbs, list) or len(limbs) != 8 or any(not (0 <= int(x) <= 127) for x in limbs):
        raise ValueError("Decrypted 56-bit key limbs are malformed.")
    raw_mode = str(obj.get("sync_mode") or entry.get("sync_mode") or "sync64").strip().lower()
    obj["sync_mode"] = "async20" if raw_mode == "async20" else "sync64"
    obj["avtr_salted"] = bool(obj.get("avtr_salted", entry.get("avtr_salted", False)))
    return obj


def sanitize_blueprint_filename(blueprint_id: str) -> str:
    raw = (blueprint_id or "").strip() or "avatar"
    cleaned = re.sub(r'[<>:"/\\|?*\s]+', "_", raw).strip("_.")
    return cleaned or "avatar"


def _collect_vault_files(clean_path: Path) -> list[Path]:
    if clean_path.is_dir():
        files = [
            p for p in clean_path.glob("*.oas.json")
            if p.is_file() and p.name.lower() != "friends.oas.json"
        ]
        files.sort(key=lambda p: p.stat().st_mtime)
        return files
    if clean_path.is_file():
        return [clean_path]
    # Fallback: if legacy ".../vault.oas.json" doesn't exist, scan its parent directory for per-avatar *.oas.json files
    if clean_path.name.lower() == "vault.oas.json" and clean_path.parent.is_dir():
        files = [
            p for p in clean_path.parent.glob("*.oas.json")
            if p.is_file() and p.name.lower() != "friends.oas.json"
        ]
        files.sort(key=lambda p: p.stat().st_mtime)
        return files
    return []


def load_decrypted_vault_detailed(
    vault_path: str | Path,
    passphrase: str,
) -> tuple[dict[str, dict[str, Any]], list[str]]:
    clean_path = Path(str(vault_path).strip().strip('"').strip("'"))
    files = _collect_vault_files(clean_path)
    if not files:
        raise FileNotFoundError(
            f"未找到密钥文件：{clean_path}\n"
            "请指向存放 <蓝图ID>.oas.json 的目录，或选择单个模型密钥 .oas.json 文件。"
        )

    decrypted: dict[str, dict[str, Any]] = {}
    failed_bps: list[str] = []
    total_entries = 0

    for fpath in files:
        raw = json.loads(fpath.read_text(encoding="utf-8-sig"))
        iterations = int(raw.get("iterations", PBKDF2_ITERATIONS))
        entries = raw.get("entries") or {}
        for bp, entry in entries.items():
            total_entries += 1
            try:
                obj = decrypt_vault_entry(passphrase, bp, entry, iterations=iterations)
                obj["source_file"] = fpath.name
                decrypted[bp] = obj
            except ValueError:
                if bp not in failed_bps:
                    failed_bps.append(bp)

    if total_entries == 0:
        raise ValueError("密钥目录/文件中还没有任何蓝图条目（entries 为空）。请先在 Unity 执行一次正式上传/构建或点「新建测试条目」。")

    if not decrypted:
        preview = ", ".join(failed_bps[:5])
        if len(failed_bps) > 5:
            preview += f" 等共 {len(failed_bps)} 条"
        raise ValueError(
            "Vault MAC verification failed (口令不匹配或密钥文件被篡改)。\n"
            f"共扫描 {len(files)} 个文件、{total_entries} 条记录: {preview}\n"
            "请勾选「显示口令」核对与 Unity Inspector「本地密钥库口令」是否完全一致；"
            "注意 Play Mode 不会写入密钥文件，须在 Edit Mode 正式构建/上传。"
        )
    return decrypted, failed_bps


def load_decrypted_vault(vault_path: str | Path, passphrase: str) -> dict[str, dict[str, Any]]:
    decrypted, _ = load_decrypted_vault_detailed(vault_path, passphrase)
    return decrypted


def save_vault_entry(
    vault_path: str | Path,
    passphrase: str,
    blueprint_id: str,
    limbs: list[int],
    param_prefix: str = "OAS_K_",
    iterations: int = PBKDF2_ITERATIONS,
    sync_mode: str = "sync64",
    avtr_salted: bool = False,
) -> Path:
    path = Path(str(vault_path).strip().strip('"').strip("'"))
    bp = blueprint_id.strip()

    # If target is a directory (or has no .json suffix), write a per-avatar standalone <blueprintId>.oas.json file.
    if path.is_dir() or not path.name.lower().endswith(".json"):
        target = path / f"{sanitize_blueprint_filename(bp)}.oas.json"
        doc = {
            "version": 1,
            "cipher": CIPHER_SUITE_ID,
            "iterations": iterations,
            "entries": {
                bp: encrypt_vault_entry(
                    passphrase, bp, limbs, param_prefix,
                    iterations=iterations, sync_mode=sync_mode, avtr_salted=avtr_salted,
                )
            },
        }
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        return target

    if path.is_file():
        doc = json.loads(path.read_text(encoding="utf-8-sig"))
    else:
        doc = {"version": 1, "cipher": CIPHER_SUITE_ID, "iterations": iterations, "entries": {}}
    doc.setdefault("entries", {})[bp] = encrypt_vault_entry(
        passphrase, bp, limbs, param_prefix,
        iterations=iterations, sync_mode=sync_mode, avtr_salted=avtr_salted,
    )
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return path


# ---------------------------------------------------------------------------
# FriendRegistry (Local Whitelist + VRChat REST API isFriend JSON/Sync)
# ---------------------------------------------------------------------------
class FriendRegistry:
    """Tracks authorized friends by VRChat userId (usr_...) and/or displayName."""

    def __init__(self, store_path: str | Path | None = None) -> None:
        self.store_path = Path(store_path) if store_path else None
        self.user_ids: set[str] = set()
        self.display_names: set[str] = set()
        self.self_names: set[str] = set()
        self.self_user_ids: set[str] = set()
        self._lock = threading.Lock()
        if self.store_path and self.store_path.is_file():
            self.load()

    def load(self) -> None:
        if not self.store_path or not self.store_path.is_file():
            return
        data = json.loads(self.store_path.read_text(encoding="utf-8"))
        with self._lock:
            self.user_ids = set(data.get("user_ids") or [])
            self.display_names = set(data.get("display_names") or [])
            self.self_names = set(data.get("self_names") or [])
            self.self_user_ids = set(data.get("self_user_ids") or [])

    def save(self) -> None:
        if not self.store_path:
            return
        with self._lock:
            payload = {
                "version": 1,
                "user_ids": sorted(self.user_ids),
                "display_names": sorted(self.display_names),
                "self_names": sorted(self.self_names),
                "self_user_ids": sorted(self.self_user_ids),
            }
        self.store_path.parent.mkdir(parents=True, exist_ok=True)
        self.store_path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    def add_friend(self, *, display_name: str = "", user_id: str = "") -> None:
        with self._lock:
            if display_name.strip():
                self.display_names.add(display_name.strip())
            if user_id.strip():
                self.user_ids.add(user_id.strip())
        self.save()

    def remove_friend(self, *, display_name: str = "", user_id: str = "") -> None:
        with self._lock:
            if display_name.strip():
                self.display_names.discard(display_name.strip())
            if user_id.strip():
                self.user_ids.discard(user_id.strip())
        self.save()

    def set_self_identity(self, *, display_name: str = "", user_id: str = "") -> None:
        with self._lock:
            if display_name.strip():
                self.self_names.add(display_name.strip())
            if user_id.strip():
                self.self_user_ids.add(user_id.strip())
        self.save()

    def import_vrchat_friends_json(self, raw_json: str | list[dict[str, Any]]) -> int:
        """Import friends from VRChat REST API /api/1/auth/user/friends JSON (honors isFriend field)."""
        items = json.loads(raw_json) if isinstance(raw_json, str) else raw_json
        if not isinstance(items, list):
            raise ValueError("Expected a JSON list of VRChat user objects.")
        added = 0
        with self._lock:
            for item in items:
                if not isinstance(item, dict):
                    continue
                if item.get("isFriend", True) is False:
                    continue
                uid = str(item.get("id") or "").strip()
                dname = str(item.get("displayName") or "").strip()
                if uid:
                    self.user_ids.add(uid)
                if dname:
                    self.display_names.add(dname)
                if uid or dname:
                    added += 1
        self.save()
        return added

    def fetch_vrchat_friends_api(self, auth_cookie: str, user_agent: str = "OpenAvatarShield/1.0") -> int:
        """Optional: fetch online + offline friends from VRChat REST API using user's auth cookie."""
        cookie = auth_cookie.strip()
        if not cookie:
            raise ValueError("VRChat auth cookie is empty.")
        if "=" not in cookie:
            cookie = f"auth={cookie}"

        total = 0
        for offline_flag in ("false", "true"):
            url = f"https://api.vrchat.cloud/api/1/auth/user/friends?n=100&offline={offline_flag}"
            req = urllib.request.Request(
                url,
                headers={"User-Agent": user_agent, "Cookie": cookie, "Accept": "application/json"},
            )
            try:
                with urllib.request.urlopen(req, timeout=10) as resp:
                    body = resp.read().decode("utf-8", errors="replace")
                    total += self.import_vrchat_friends_json(body)
            except urllib.error.URLError as exc:
                raise RuntimeError(f"VRChat API request failed: {exc}") from exc
        return total

    def is_friend(self, display_name: str, user_id: str | None = None) -> bool:
        dname = (display_name or "").strip()
        uid = (user_id or "").strip()
        with self._lock:
            if uid and (uid in self.user_ids or uid in self.self_user_ids):
                return True
            if dname and (dname in self.display_names or dname in self.self_names):
                return True
            return False

    def snapshot(self) -> dict[str, Any]:
        with self._lock:
            return {
                "user_ids": sorted(self.user_ids),
                "display_names": sorted(self.display_names),
                "count": len(self.user_ids | self.display_names),
            }


# ---------------------------------------------------------------------------
# VrcLogRoomWatcher (Monitors VRChat output_log_*.txt for OnPlayerJoined/Left)
# ---------------------------------------------------------------------------
def detect_default_vrc_log_dir() -> Path | None:
    if sys.platform == "win32":
        local_app = os.environ.get("LOCALAPPDATA", "")
        if local_app:
            cand = (Path(local_app) / ".." / "LocalLow" / "VRChat" / "VRChat").resolve()
            if cand.is_dir():
                return cand
    # WSL convenience auto-detect if /mnt/c exists
    users_root = Path("/mnt/c/Users")
    if users_root.is_dir():
        for udir in users_root.iterdir():
            cand = udir / "AppData" / "LocalLow" / "VRChat" / "VRChat"
            if cand.is_dir():
                return cand
    return None


def detect_recent_local_avatar_from_osc_dir(
    log_dir: Path | None,
    known_blueprints: set[str] | dict[str, Any],
) -> str | None:
    """Inspect VRChat's local OSC avatar cache (OSC/usr_*/Avatars/avtr_*.json) for the most recently used authorized avatar."""
    if not log_dir or not known_blueprints:
        return None
    osc_root = log_dir / "OSC"
    if not osc_root.is_dir():
        return None
    best_bp: str | None = None
    best_mtime = -1.0
    try:
        for usr_dir in osc_root.iterdir():
            av_dir = usr_dir / "Avatars"
            if not av_dir.is_dir():
                continue
            for jf in av_dir.glob("avtr_*.json"):
                bp = jf.stem
                if bp in known_blueprints:
                    mt = jf.stat().st_mtime
                    if mt > best_mtime:
                        best_mtime = mt
                        best_bp = bp
    except OSError:
        return None
    return best_bp


_RE_JOIN = re.compile(r"\[Behaviour\]\s+OnPlayerJoined\s+(.+?)(?:\s+\((usr_[0-9a-zA-Z_-]+)\))?\s*$")
_RE_LEFT = re.compile(r"\[Behaviour\]\s+OnPlayerLeft\s+(.+?)(?:\s+\((usr_[0-9a-zA-Z_-]+)\))?\s*$")
_RE_ROOM = re.compile(r"\[Behaviour\]\s+Entering Room:\s*(.+?)\s*$")
_RE_AUTH_USER = re.compile(r"User Authenticated:\s*(.+?)\s+\((usr_[0-9a-zA-Z_-]+)\)")
_RE_LOCAL_AVATAR_OSC = re.compile(r"(?:OSC|avatar/change|Local\s+Player)[^\r\n]*?(avtr_[0-9a-fA-F-]{8,})", re.IGNORECASE)


class VrcLogRoomWatcher:
    def __init__(
        self,
        friends: FriendRegistry,
        *,
        log_dir: str | Path | None = None,
        on_room_changed: Callable[[], None] | None = None,
        on_avatar_detected: Callable[[str], None] | None = None,
        on_player_joined: Callable[[str, str], None] | None = None,
    ) -> None:
        self.friends = friends
        self.log_dir = Path(log_dir) if log_dir else detect_default_vrc_log_dir()
        self.on_room_changed = on_room_changed
        self.on_avatar_detected = on_avatar_detected
        self.on_player_joined = on_player_joined

        self.current_world: str = ""
        self.detected_local_avatar: str | None = None
        self.players: dict[str, dict[str, Any]] = {}
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self._active_file: Path | None = None
        self._file_offset: int = 0

    def ingest_line(self, line: str) -> bool:
        """Parse a single VRChat output_log line; returns True if room membership or avatar changed."""
        m_auth = _RE_AUTH_USER.search(line)
        if m_auth:
            self.friends.set_self_identity(display_name=m_auth.group(1).strip(), user_id=m_auth.group(2).strip())
            return False

        m_av = _RE_LOCAL_AVATAR_OSC.search(line)
        if m_av:
            bp = m_av.group(1).strip()
            changed = False
            with self._lock:
                if self.detected_local_avatar != bp:
                    self.detected_local_avatar = bp
                    changed = True
            if changed and self.on_avatar_detected:
                self.on_avatar_detected(bp)
            return changed

        m_room = _RE_ROOM.search(line)
        if m_room:
            with self._lock:
                self.current_world = m_room.group(1).strip()
                self.players.clear()
            if self.on_room_changed:
                self.on_room_changed()
            return True

        m_join = _RE_JOIN.search(line)
        if m_join:
            dname = m_join.group(1).strip()
            uid = (m_join.group(2) or "").strip()
            with self._lock:
                self.players[dname] = {
                    "display_name": dname,
                    "user_id": uid,
                    "is_friend": self.friends.is_friend(dname, uid),
                    "joined_utc": datetime.now(timezone.utc).strftime("%H:%M:%S"),
                }
            if self.on_room_changed:
                self.on_room_changed()
            if self.on_player_joined:
                self.on_player_joined(dname, uid)
            return True

        m_left = _RE_LEFT.search(line)
        if m_left:
            dname = m_left.group(1).strip()
            removed = False
            with self._lock:
                if dname in self.players:
                    del self.players[dname]
                    removed = True
            if removed and self.on_room_changed:
                self.on_room_changed()
            return removed

        return False

    def refresh_friend_flags(self) -> None:
        with self._lock:
            for p in self.players.values():
                p["is_friend"] = self.friends.is_friend(p["display_name"], p.get("user_id"))

    def has_non_friends(self) -> bool:
        self.refresh_friend_flags()
        with self._lock:
            return any(not p["is_friend"] for p in self.players.values())

    def snapshot_players(self) -> list[dict[str, Any]]:
        self.refresh_friend_flags()
        with self._lock:
            return [dict(p) for p in self.players.values()]

    def start(self) -> None:
        self._stop.clear()
        self._thread = threading.Thread(target=self._poll_loop, daemon=True)
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        if self._thread is not None:
            self._thread.join(timeout=1.0)
            self._thread = None

    def _find_latest_log(self) -> Path | None:
        if not self.log_dir or not self.log_dir.is_dir():
            return None
        logs = sorted(self.log_dir.glob("output_log_*.txt"), key=lambda p: p.stat().st_mtime, reverse=True)
        return logs[0] if logs else None

    def _poll_loop(self) -> None:
        while not self._stop.wait(0.35):
            latest = self._find_latest_log()
            if latest is None:
                continue
            if self._active_file != latest:
                self._active_file = latest
                self._file_offset = 0
            try:
                size = latest.stat().st_size
                if size < self._file_offset:
                    self._file_offset = 0
                if size > self._file_offset:
                    with latest.open("r", encoding="utf-8", errors="replace") as fh:
                        fh.seek(self._file_offset)
                        for ln in fh:
                            self.ingest_line(ln)
                        self._file_offset = fh.tell()
            except OSError:
                continue


# ---------------------------------------------------------------------------
# OSC Companion Daemon (Listens 9001 for /avatar/change, Sends 9000 Key + Progress)
# ---------------------------------------------------------------------------
class OscCompanionDaemon:
    def __init__(
        self,
        keys_by_blueprint: dict[str, dict[str, Any]],
        *,
        listen_host: str = "127.0.0.1",
        listen_port: int = 9001,
        send_host: str = "127.0.0.1",
        send_port: int = 9000,
        refresh_interval: float = 3.0,
        progress_duration: float = 0.45,
        progress_steps: int = 10,
        async_release_delay: float = 0.35,
        async_setup_delay: float = 0.35,
        async_strobe_delay: float = 0.35,
        async_carousel_interval: float = 1.5,
        friend_only_auto_lock: bool = False,
        room_watcher: VrcLogRoomWatcher | None = None,
        verbose: bool = True,
    ) -> None:
        self.keys_by_blueprint = keys_by_blueprint
        self.listen_host = listen_host
        self.listen_port = listen_port
        self.send_host = send_host
        self.send_port = send_port
        self.refresh_interval = refresh_interval
        self.progress_duration = max(0.0, float(progress_duration))
        self.progress_steps = max(1, int(progress_steps))
        self.async_release_delay = max(0.0, float(async_release_delay))
        self.async_setup_delay = max(0.0, float(async_setup_delay))
        self.async_strobe_delay = max(0.0, float(async_strobe_delay))
        self.async_carousel_interval = max(0.0, float(async_carousel_interval))
        self.friend_only_auto_lock = friend_only_auto_lock
        self.room_watcher = room_watcher
        self.verbose = verbose

        self._recv_sock: socket.socket | None = None
        self._send_sock: socket.socket | None = None
        self._stop_event = threading.Event()
        self._cancel_event = threading.Event()
        self._recv_thread: threading.Thread | None = None
        self._refresh_thread: threading.Thread | None = None
        self._lock = threading.Lock()
        self._transfer_gen: int = 0
        self._carousel_group: int = 0

        self.active_blueprint: str | None = None
        self.active_prefix: str | None = None
        self.active_sync_mode: str = "sync64"
        self.active_avtr_salted: bool = False
        self.is_unlocked: bool = False
        self.current_progress: float = 0.0
        self.locked_by_friend_guard: bool = False
        self.event_logs: deque[dict[str, str]] = deque(maxlen=200)

        if self.room_watcher is not None:
            self.room_watcher.on_room_changed = self.evaluate_room_policy
            self.room_watcher.on_avatar_detected = self._on_log_avatar_detected
            self.room_watcher.on_player_joined = self._on_player_joined

    def _log(self, msg: str, level: str = "info") -> None:
        ts = datetime.now().strftime("%H:%M:%S")
        self.event_logs.append({"time": ts, "level": level, "message": msg})
        if self.verbose:
            print(f"[{ts}] {msg}", flush=True)

    def _send_param(self, addr: str, val: Any) -> None:
        if self._send_sock is None:
            return
        pkt = encode_osc_message(addr, val)
        self._send_sock.sendto(pkt, (self.send_host, self.send_port))

    def send_limbs(self, param_prefix: str, limbs: list[int]) -> None:
        if self._send_sock is None:
            return
        for i, val in enumerate(limbs):
            self._send_param(f"/avatar/parameters/{param_prefix}{i}", float(val) / 127.0)

    def send_unlock(self, param_prefix: str, unlocked: bool) -> None:
        flag = bool(unlocked)
        self.current_progress = 1.0 if flag else 0.0
        if self._send_sock is None:
            return
        self._send_param(f"/avatar/parameters/{param_prefix}Unlock", flag)

    def _send_async20_lock(self, param_prefix: str) -> None:
        if self._send_sock is None:
            return
        self._send_param(f"/avatar/parameters/{param_prefix}WE", False)
        self._send_param(f"/avatar/parameters/{param_prefix}En", False)
        self._send_param(f"/avatar/parameters/{param_prefix}G0", False)
        self._send_param(f"/avatar/parameters/{param_prefix}G1", False)
        self._send_param(f"/avatar/parameters/{param_prefix}D0", 0.0)
        self._send_param(f"/avatar/parameters/{param_prefix}D1", 0.0)

    def _sleep_cancellable(self, seconds: float, expected_gen: int) -> bool:
        if seconds <= 0.0:
            return not self._stop_event.is_set() and self._transfer_gen == expected_gen
        deadline = time.monotonic() + seconds
        while True:
            if self._stop_event.is_set() or self._transfer_gen != expected_gen:
                return False
            rem = deadline - time.monotonic()
            if rem <= 0.0:
                return True
            self._cancel_event.wait(min(rem, 0.02))

    def _send_async20_frame(
        self,
        param_prefix: str,
        group_idx: int,
        d0_limb: int,
        d1_limb: int,
        *,
        need_release: bool,
        expected_gen: int,
    ) -> bool:
        """Strict 3-beat handshake: WE=0 (release) -> set G0/G1/D0/D1 (setup) -> WE=1 (strobe)."""
        if self._send_sock is None:
            return False
        if need_release:
            self._send_param(f"/avatar/parameters/{param_prefix}WE", False)
            if not self._sleep_cancellable(self.async_release_delay, expected_gen):
                return False

        self._send_param(f"/avatar/parameters/{param_prefix}En", True)
        self._send_param(f"/avatar/parameters/{param_prefix}WE", False)
        self._send_param(f"/avatar/parameters/{param_prefix}G0", bool(group_idx & 1))
        self._send_param(f"/avatar/parameters/{param_prefix}G1", bool((group_idx >> 1) & 1))
        self._send_param(f"/avatar/parameters/{param_prefix}D0", float(d0_limb) / 127.0)
        self._send_param(f"/avatar/parameters/{param_prefix}D1", float(d1_limb) / 127.0)
        if not self._sleep_cancellable(self.async_setup_delay, expected_gen):
            return False

        self._send_param(f"/avatar/parameters/{param_prefix}WE", True)
        if not self._sleep_cancellable(self.async_strobe_delay, expected_gen):
            return False
        return True

    @staticmethod
    def _resolve_wire_limbs(entry: dict[str, Any], blueprint_id: str) -> list[int]:
        raw_limbs = [int(x) for x in entry["limbs"]]
        if entry.get("avtr_salted"):
            return derive_blueprint_salted_limbs(raw_limbs, blueprint_id)
        return raw_limbs

    def unlock_blueprint(self, blueprint_id: str, *, bypass_friend_guard: bool = False) -> bool:
        with self._lock:
            self._transfer_gen += 1
            my_gen = self._transfer_gen
            self._cancel_event.set()
            self._cancel_event.clear()

            entry = self.keys_by_blueprint.get(blueprint_id)
            if entry is None:
                prev_prefix = self.active_prefix if self.is_unlocked else None
                prev_mode = self.active_sync_mode
                self.active_blueprint = blueprint_id
                self.active_prefix = None
                self.active_sync_mode = "sync64"
                self.active_avtr_salted = False
                self.is_unlocked = False
                self.current_progress = 0.0
                self.locked_by_friend_guard = False
                if prev_prefix:
                    if prev_mode == "async20":
                        self._send_async20_lock(prev_prefix)
                    else:
                        self.send_unlock(prev_prefix, False)
                        self.send_limbs(prev_prefix, [0] * 8)
                self._log(f"[OAS-OSC] Unauthorized/unknown avatar '{blueprint_id}' -> key NOT sent (locked).", "warn")
                return False

            prefix = str(entry["param_prefix"])
            limbs = self._resolve_wire_limbs(entry, blueprint_id)
            mode = "async20" if str(entry.get("sync_mode", "sync64")).lower() == "async20" else "sync64"
            self.active_blueprint = blueprint_id
            self.active_prefix = prefix
            self.active_sync_mode = mode
            self.active_avtr_salted = bool(entry.get("avtr_salted", False))

            if (
                not bypass_friend_guard
                and self.friend_only_auto_lock
                and self.room_watcher is not None
                and self.room_watcher.has_non_friends()
            ):
                self.is_unlocked = False
                self.current_progress = 0.0
                self.locked_by_friend_guard = True
                if mode == "async20":
                    self._send_async20_lock(prefix)
                else:
                    self.send_unlock(prefix, False)
                    self.send_limbs(prefix, [0] * 8)
                self._log(f"[OAS-OSC] Friend Guard active: non-friend in room -> keeping '{blueprint_id}' locked.", "warn")
                return False

            self.locked_by_friend_guard = False
            if mode == "sync64":
                self.is_unlocked = True
                self.send_limbs(prefix, limbs)
                self.send_unlock(prefix, True)
                self._log(
                    f"[OAS-OSC] Verified '{blueprint_id}' (sync64) -> sent /avatar/parameters/{prefix}0..7 + Unlock=True.",
                    "ok",
                )
                return True

        # Async 20-bit 4-frame TDM transmission runs outside self._lock so lock_current can interrupt immediately
        self.current_progress = 0.0
        for g in range(4):
            ok = self._send_async20_frame(
                prefix,
                g,
                limbs[2 * g],
                limbs[2 * g + 1],
                need_release=(g > 0),
                expected_gen=my_gen,
            )
            if not ok:
                return False
            self.current_progress = (g + 1) * 0.25

        with self._lock:
            if self._transfer_gen != my_gen:
                return False
            self._send_param(f"/avatar/parameters/{prefix}WE", False)
            self._carousel_group = 0
            self.is_unlocked = True
            self.current_progress = 1.0
            self._log(
                f"[OAS-OSC] Verified '{blueprint_id}' (async20 · 20 bits) -> latched 4 TDM frames to '{prefix}D0/D1/G0/G1/WE/En'.",
                "ok",
            )
            return True

    def lock_current(self, reason: str = "manual") -> None:
        with self._lock:
            self._transfer_gen += 1
            self._cancel_event.set()
            prefix = self.active_prefix
            mode = self.active_sync_mode
            bp = self.active_blueprint
            self.is_unlocked = False
            self.current_progress = 0.0
            if prefix:
                if mode == "async20":
                    self._send_async20_lock(prefix)
                    self._log(f"[OAS-OSC] Locked '{bp}' ({reason}) -> sent En=False & cleared '{prefix}*'.", "warn")
                else:
                    self.send_unlock(prefix, False)
                    self.send_limbs(prefix, [0] * 8)
                    self._log(f"[OAS-OSC] Locked '{bp}' ({reason}) -> sent Unlock=False & 8x 0.0 to '{prefix}*'.", "warn")

    def evaluate_room_policy(self) -> None:
        if not self.friend_only_auto_lock or self.room_watcher is None:
            return
        if self.room_watcher.has_non_friends():
            if self.is_unlocked:
                self.locked_by_friend_guard = True
                self.lock_current(reason="non-friend joined room")
        else:
            if self.locked_by_friend_guard and self.active_blueprint:
                self._log("[OAS-OSC] All players in room are friends -> auto-unlocking.", "ok")
                self.unlock_blueprint(self.active_blueprint)

    def _on_log_avatar_detected(self, blueprint_id: str) -> None:
        bp = (blueprint_id or "").strip()
        if not bp or bp not in self.keys_by_blueprint:
            return
        with self._lock:
            if self.active_blueprint == bp and self.is_unlocked:
                return
        self._log(f"[OAS-OSC] 从 VRChat 日志检测到当前模型 '{bp}' -> 自动开始解锁。", "info")
        threading.Thread(
            target=self.unlock_blueprint,
            args=(bp,),
            kwargs={"bypass_friend_guard": False},
            daemon=True,
        ).start()

    def _on_player_joined(self, display_name: str, user_id: str) -> None:
        with self._lock:
            if not self.is_unlocked or self.locked_by_friend_guard:
                return
            bp = self.active_blueprint
            prefix = self.active_prefix
            mode = self.active_sync_mode
            entry = self.keys_by_blueprint.get(bp) if bp else None
            if not bp or not prefix or entry is None:
                return
            if mode == "sync64":
                limbs = self._resolve_wire_limbs(entry, bp)
                self.send_limbs(prefix, limbs)
                self.send_unlock(prefix, True)
                self._log(f"[OAS-OSC] 新玩家 '{display_name}' 加入房间 -> 已立即重发密钥状态。", "info")

    def try_auto_detect_current_avatar(self) -> str | None:
        """Attempt to auto-detect and unlock the currently worn avatar from watcher state or local VRChat OSC cache."""
        if not self.keys_by_blueprint:
            return None
        cand: str | None = None
        if self.room_watcher is not None:
            if self.room_watcher.detected_local_avatar in self.keys_by_blueprint:
                cand = self.room_watcher.detected_local_avatar
            else:
                cand = detect_recent_local_avatar_from_osc_dir(self.room_watcher.log_dir, self.keys_by_blueprint)
        if cand:
            with self._lock:
                if self.active_blueprint == cand and self.is_unlocked:
                    return cand
            self._log(f"[OAS-OSC] 启动自动识别当前穿戴模型 '{cand}' -> 开始自动解锁。", "info")
            threading.Thread(
                target=self.unlock_blueprint,
                args=(cand,),
                kwargs={"bypass_friend_guard": False},
                daemon=True,
            ).start()
        return cand

    def start(self) -> int:
        self._recv_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self._recv_sock.bind((self.listen_host, self.listen_port))
        self._recv_sock.settimeout(0.2)
        bound_port = self._recv_sock.getsockname()[1]

        self._send_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self._stop_event.clear()

        self._recv_thread = threading.Thread(target=self._recv_loop, daemon=True)
        self._recv_thread.start()

        if self.refresh_interval > 0.0 or self.async_carousel_interval > 0.0:
            self._refresh_thread = threading.Thread(target=self._refresh_loop, daemon=True)
            self._refresh_thread.start()

        if self.room_watcher is not None:
            self.room_watcher.start()

        self._log(
            f"[OAS-OSC] Listening on {self.listen_host}:{bound_port} -> sending to {self.send_host}:{self.send_port} "
            f"({len(self.keys_by_blueprint)} authorized blueprint(s)).",
            "ok",
        )
        self.try_auto_detect_current_avatar()
        return bound_port

    def stop(self) -> None:
        self._stop_event.set()
        self._cancel_event.set()
        if self.room_watcher is not None:
            self.room_watcher.stop()
        if self._recv_thread is not None:
            self._recv_thread.join(timeout=1.0)
            self._recv_thread = None
        if self._refresh_thread is not None:
            self._refresh_thread.join(timeout=1.0)
            self._refresh_thread = None
        if self._recv_sock is not None:
            self._recv_sock.close()
            self._recv_sock = None
        if self._send_sock is not None:
            self._send_sock.close()
            self._send_sock = None

    def _recv_loop(self) -> None:
        assert self._recv_sock is not None
        while not self._stop_event.is_set():
            try:
                data, _ = self._recv_sock.recvfrom(4096)
            except socket.timeout:
                continue
            except OSError:
                break
            for addr, args in decode_osc_packet(data):
                if addr == "/avatar/change" and args and isinstance(args[0], str):
                    self.unlock_blueprint(args[0].strip())

    def _refresh_loop(self) -> None:
        while not self._stop_event.is_set():
            with self._lock:
                mode = self.active_sync_mode
                unlocked = self.is_unlocked
                bp = self.active_blueprint
                prefix = self.active_prefix
                my_gen = self._transfer_gen
                g = self._carousel_group
                entry = self.keys_by_blueprint.get(bp) if (unlocked and bp) else None

            wait_s = self.async_carousel_interval if mode == "async20" else self.refresh_interval
            if wait_s <= 0.0:
                if self._stop_event.wait(0.25):
                    break
                continue
            if self._stop_event.wait(wait_s):
                break

            if not unlocked or entry is None or not prefix or not bp:
                continue

            limbs = self._resolve_wire_limbs(entry, bp)
            if mode == "async20":
                ok = self._send_async20_frame(
                    prefix,
                    g,
                    limbs[2 * g],
                    limbs[2 * g + 1],
                    need_release=True,
                    expected_gen=my_gen,
                )
                if ok:
                    with self._lock:
                        if self._transfer_gen == my_gen and self.is_unlocked:
                            self._send_param(f"/avatar/parameters/{prefix}WE", False)
                            self._carousel_group = (g + 1) % 4
            else:
                with self._lock:
                    if self.is_unlocked and self.active_prefix == prefix:
                        self.send_limbs(prefix, limbs)
                        self.send_unlock(prefix, True)


def build_arg_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="oas_osc_companion",
        description="OpenAvatarShield 1.0 OSC Companion — runtime blueprintId check, isFriend guard & 56-bit key injector.",
    )
    p.add_argument("--vault", type=Path, default=Path("OpenAvatarShieldVault"), help="Directory of per-avatar *.oas.json files or a single .oas.json file")
    p.add_argument("--passphrase", type=str, default=None, help="Vault passphrase (omit to prompt securely)")
    p.add_argument("--listen-port", type=int, default=9001, help="VRChat OSC output port (default: 9001)")
    p.add_argument("--send-port", type=int, default=9000, help="VRChat OSC input port (default: 9000)")
    p.add_argument("--refresh-interval", type=float, default=3.0, help="Periodic key refresh seconds (0 to disable)")
    p.add_argument("--friends-file", type=Path, default=Path("OpenAvatarShieldVault/friends.oas.json"), help="Local friend whitelist JSON")
    p.add_argument("--friend-only", action="store_true", help="Auto-lock when non-friends are detected in VRChat room log")
    p.add_argument("--vrc-log-dir", type=Path, default=None, help="Optional VRChat output_log_*.txt directory")
    p.add_argument("--once", type=str, default=None, metavar="BLUEPRINT_ID", help="Send unlock key once for blueprintId and exit")
    p.add_argument("--lock", type=str, default=None, metavar="BLUEPRINT_ID", help="Send lock (0.0) once for blueprintId and exit")
    p.add_argument("--create-demo-entry", type=str, default=None, metavar="BLUEPRINT_ID", help="Create a random 56-bit demo vault entry")
    p.add_argument("--param-prefix", type=str, default="OAS_K_", help="Parameter prefix for --create-demo-entry")
    p.add_argument("--sync-mode", choices=("sync64", "async20"), default="sync64", help="Sync protocol mode for --create-demo-entry")
    p.add_argument("--avtr-salted", action="store_true", help="Bind demo entry key derivation to blueprintId via HMAC-SHA256")
    return p


def main(argv: list[str] | None = None) -> int:
    args = build_arg_parser().parse_args(argv)
    passphrase = args.passphrase
    if passphrase is None:
        passphrase = getpass.getpass("Vault passphrase: ")

    if args.create_demo_entry:
        limbs = [secrets.randbelow(128) for _ in range(8)]
        if not any(limbs):
            limbs[0] = 1
        out = save_vault_entry(
            args.vault, passphrase, args.create_demo_entry, limbs, args.param_prefix,
            sync_mode=args.sync_mode, avtr_salted=args.avtr_salted,
        )
        print(f"Saved encrypted 56-bit entry for '{args.create_demo_entry}' to {out}")
        return 0

    keys = load_decrypted_vault(args.vault, passphrase)
    friends = FriendRegistry(args.friends_file)
    watcher = VrcLogRoomWatcher(friends, log_dir=args.vrc_log_dir)
    daemon = OscCompanionDaemon(
        keys,
        listen_port=args.listen_port,
        send_port=args.send_port,
        refresh_interval=args.refresh_interval,
        friend_only_auto_lock=args.friend_only,
        room_watcher=watcher,
    )

    if args.once or args.lock:
        daemon._send_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            if args.once:
                return 0 if daemon.unlock_blueprint(args.once) else 1
            entry = keys.get(args.lock)
            if entry is None:
                print(f"Blueprint '{args.lock}' not found in vault.", file=sys.stderr)
                return 1
            daemon.send_unlock(entry["param_prefix"], False)
            daemon.send_limbs(entry["param_prefix"], [0] * 8)
            print(f"Locked '{args.lock}'.")
            return 0
        finally:
            daemon._send_sock.close()

    daemon.start()
    print("Commands: lock | unlock | status | quit")
    try:
        while True:
            cmd = input("> ").strip().lower()
            if cmd in ("quit", "exit", "q"):
                break
            elif cmd == "lock":
                daemon.lock_current()
            elif cmd == "unlock":
                if daemon.active_blueprint:
                    daemon.unlock_blueprint(daemon.active_blueprint)
                else:
                    print("No active avatar detected yet; waiting for /avatar/change from VRChat.")
            elif cmd == "status":
                print(
                    f"active_blueprint={daemon.active_blueprint}, unlocked={daemon.is_unlocked}, "
                    f"progress={daemon.current_progress:.0%}, prefix={daemon.active_prefix}"
                )
    except (EOFError, KeyboardInterrupt):
        pass
    finally:
        daemon.stop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
