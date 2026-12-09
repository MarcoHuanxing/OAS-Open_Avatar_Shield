#!/usr/bin/env python3
"""
OpenAvatarShield v0.2 OSC Companion App (MIT License)
Zero external dependencies — pure Python 3 stdlib!

Listens for VRChat OSC /avatar/change on UDP 127.0.0.1:9001, verifies the live
blueprintId against your locally encrypted vault.oas.json (PBKDF2-HMAC-SHA256 +
HMAC-SHA256-CTR + Encrypt-then-MAC), and transmits the 56-bit unlock key as 8
quantized floats (/avatar/parameters/<prefix>0..7) to VRChat on UDP 127.0.0.1:9000.
"""

from __future__ import annotations

import argparse
import base64
import getpass
import hashlib
import hmac
import json
import os
import secrets
import socket
import struct
import sys
import threading
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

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
    """Decode an OSC message or #bundle into a list of (address, args)."""
    if not data:
        return []
    if data.startswith(b"#bundle\x00"):
        messages: list[tuple[str, list[Any]]] = []
        off = 16  # 8 bytes '#bundle\0' + 8 bytes timetag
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
def _derive_master_key(passphrase: str, salt: bytes, iterations: int = PBKDF2_ITERATIONS) -> tuple[bytes, bytes]:
    master = hashlib.pbkdf2_hmac("sha256", passphrase.encode("utf-8"), salt, iterations, dklen=64)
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


def encrypt_vault_entry(
    passphrase: str,
    blueprint_id: str,
    limbs: list[int],
    param_prefix: str = "OAS_K_",
    iterations: int = PBKDF2_ITERATIONS,
) -> dict[str, str]:
    if len(limbs) != 8 or any(not (0 <= x <= 127) for x in limbs):
        raise ValueError("limbs must be 8 integers in [0..127]")
    bp = blueprint_id.strip()
    prefix = param_prefix.strip()
    salt = secrets.token_bytes(16)
    nonce = secrets.token_bytes(16)
    enc_key, mac_key = _derive_master_key(passphrase, salt, iterations)

    plaintext = json.dumps(
        {"blueprint_id": bp, "limbs": list(limbs), "param_prefix": prefix},
        separators=(",", ":"),
    ).encode("utf-8")
    ciphertext = _hmac_sha256_ctr_xor(enc_key, nonce, plaintext)
    mac = _compute_entry_mac(mac_key, bp, prefix, salt, nonce, ciphertext)

    return {
        "salt_b64": base64.b64encode(salt).decode("ascii"),
        "nonce_b64": base64.b64encode(nonce).decode("ascii"),
        "ciphertext_b64": base64.b64encode(ciphertext).decode("ascii"),
        "mac_b64": base64.b64encode(mac).decode("ascii"),
        "param_prefix": prefix,
        "updated_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }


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

    enc_key, mac_key = _derive_master_key(passphrase, salt, iterations)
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
    return obj


def load_decrypted_vault(vault_path: str | Path, passphrase: str) -> dict[str, dict[str, Any]]:
    raw = json.loads(Path(vault_path).read_text(encoding="utf-8"))
    iterations = int(raw.get("iterations", PBKDF2_ITERATIONS))
    entries = raw.get("entries") or {}
    decrypted: dict[str, dict[str, Any]] = {}
    for bp, entry in entries.items():
        decrypted[bp] = decrypt_vault_entry(passphrase, bp, entry, iterations=iterations)
    return decrypted


def save_vault_entry(
    vault_path: str | Path,
    passphrase: str,
    blueprint_id: str,
    limbs: list[int],
    param_prefix: str = "OAS_K_",
    iterations: int = PBKDF2_ITERATIONS,
) -> Path:
    path = Path(vault_path)
    if path.is_file():
        doc = json.loads(path.read_text(encoding="utf-8"))
    else:
        doc = {"version": 1, "cipher": CIPHER_SUITE_ID, "iterations": iterations, "entries": {}}
    doc.setdefault("entries", {})[blueprint_id.strip()] = encrypt_vault_entry(
        passphrase, blueprint_id, limbs, param_prefix, iterations=iterations
    )
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    return path


# ---------------------------------------------------------------------------
# OSC Companion Daemon (Listens 9001 for /avatar/change, Sends 9000 Key Limbs)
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
        refresh_interval: float = 0.0,
        verbose: bool = True,
    ) -> None:
        self.keys_by_blueprint = keys_by_blueprint
        self.listen_host = listen_host
        self.listen_port = listen_port
        self.send_host = send_host
        self.send_port = send_port
        self.refresh_interval = refresh_interval
        self.verbose = verbose

        self._recv_sock: socket.socket | None = None
        self._send_sock: socket.socket | None = None
        self._stop_event = threading.Event()
        self._recv_thread: threading.Thread | None = None
        self._refresh_thread: threading.Thread | None = None
        self._lock = threading.Lock()

        self.active_blueprint: str | None = None
        self.active_prefix: str | None = None
        self.is_unlocked: bool = False

    def _log(self, msg: str) -> None:
        if self.verbose:
            print(msg, flush=True)

    def send_limbs(self, param_prefix: str, limbs: list[int]) -> None:
        assert self._send_sock is not None
        for i, val in enumerate(limbs):
            addr = f"/avatar/parameters/{param_prefix}{i}"
            pkt = encode_osc_message(addr, float(val) / 127.0)
            self._send_sock.sendto(pkt, (self.send_host, self.send_port))

    def unlock_blueprint(self, blueprint_id: str) -> bool:
        with self._lock:
            entry = self.keys_by_blueprint.get(blueprint_id)
            if entry is None:
                prev_prefix = self.active_prefix if self.is_unlocked else None
                self.active_blueprint = blueprint_id
                self.active_prefix = None
                self.is_unlocked = False
                if prev_prefix:
                    self.send_limbs(prev_prefix, [0] * 8)
                self._log(f"[OAS-OSC] Unauthorized/unknown avatar '{blueprint_id}' -> key NOT sent (locked).")
                return False

            prefix = str(entry["param_prefix"])
            limbs = [int(x) for x in entry["limbs"]]
            self.send_limbs(prefix, limbs)
            self.active_blueprint = blueprint_id
            self.active_prefix = prefix
            self.is_unlocked = True
            self._log(f"[OAS-OSC] Verified '{blueprint_id}' -> transmitted 56-bit key on '{prefix}0..7'.")
            return True

    def lock_current(self) -> None:
        with self._lock:
            if self.active_prefix:
                self.send_limbs(self.active_prefix, [0] * 8)
                self._log(f"[OAS-OSC] Locked '{self.active_blueprint}' (sent 0.0 to '{self.active_prefix}0..7').")
            self.is_unlocked = False

    def start(self) -> int:
        self._recv_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self._recv_sock.bind((self.listen_host, self.listen_port))
        self._recv_sock.settimeout(0.2)
        bound_port = self._recv_sock.getsockname()[1]

        self._send_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self._stop_event.clear()

        self._recv_thread = threading.Thread(target=self._recv_loop, daemon=True)
        self._recv_thread.start()

        if self.refresh_interval > 0.0:
            self._refresh_thread = threading.Thread(target=self._refresh_loop, daemon=True)
            self._refresh_thread.start()

        self._log(
            f"[OAS-OSC] Listening on {self.listen_host}:{bound_port} -> sending to {self.send_host}:{self.send_port} "
            f"({len(self.keys_by_blueprint)} authorized blueprint(s))."
        )
        return bound_port

    def stop(self) -> None:
        self._stop_event.set()
        if self._recv_thread is not None:
            self._recv_thread.join(timeout=1.0)
        if self._refresh_thread is not None:
            self._refresh_thread.join(timeout=1.0)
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
        while not self._stop_event.wait(self.refresh_interval):
            with self._lock:
                if self.is_unlocked and self.active_blueprint and self.active_prefix:
                    entry = self.keys_by_blueprint.get(self.active_blueprint)
                    if entry is not None:
                        self.send_limbs(self.active_prefix, [int(x) for x in entry["limbs"]])


def build_arg_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="oas_osc_companion",
        description="OpenAvatarShield v0.2 OSC Companion — runtime blueprintId check & 56-bit key injector.",
    )
    p.add_argument("--vault", type=Path, default=Path("OpenAvatarShieldVault/vault.oas.json"), help="Path to vault.oas.json")
    p.add_argument("--passphrase", type=str, default=None, help="Vault passphrase (omit to prompt securely)")
    p.add_argument("--listen-port", type=int, default=9001, help="VRChat OSC output port to listen on (default: 9001)")
    p.add_argument("--send-port", type=int, default=9000, help="VRChat OSC input port to send to (default: 9000)")
    p.add_argument("--refresh-interval", type=float, default=3.0, help="Periodic key refresh seconds (0 to disable)")
    p.add_argument("--once", type=str, default=None, metavar="BLUEPRINT_ID", help="Send unlock key once for blueprintId and exit")
    p.add_argument("--lock", type=str, default=None, metavar="BLUEPRINT_ID", help="Send lock (0.0) once for blueprintId and exit")
    p.add_argument("--create-demo-entry", type=str, default=None, metavar="BLUEPRINT_ID", help="Create a random 56-bit demo vault entry")
    p.add_argument("--param-prefix", type=str, default="OAS_K_", help="Parameter prefix for --create-demo-entry")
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
        out = save_vault_entry(args.vault, passphrase, args.create_demo_entry, limbs, args.param_prefix)
        print(f"Saved encrypted 56-bit entry for '{args.create_demo_entry}' to {out}")
        return 0

    keys = load_decrypted_vault(args.vault, passphrase)
    daemon = OscCompanionDaemon(
        keys,
        listen_port=args.listen_port,
        send_port=args.send_port,
        refresh_interval=args.refresh_interval,
    )

    if args.once or args.lock:
        daemon._send_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            if args.once:
                ok = daemon.unlock_blueprint(args.once)
                return 0 if ok else 1
            entry = keys.get(args.lock)
            if entry is None:
                print(f"Blueprint '{args.lock}' not found in vault.", file=sys.stderr)
                return 1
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
                    f"active_blueprint={daemon.active_blueprint}, "
                    f"unlocked={daemon.is_unlocked}, prefix={daemon.active_prefix}"
                )
    except (EOFError, KeyboardInterrupt):
        pass
    finally:
        daemon.stop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
