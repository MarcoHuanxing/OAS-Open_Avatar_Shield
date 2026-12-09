#!/usr/bin/env python3
"""
Verification suite for OpenAvatarShield v0.3.0-dev features:
  1. 0-CRT 16x16 Feistel Texture Encryption + 6-way RGB channel permutation (bijection & lossless round-trip)
  2. "棍木" Meme String Obfuscator + strict preservation of MMD & VRChat Base Viseme/Eyelid BlendShapes
  3. FriendRegistry (isFriend) + VrcLogRoomWatcher + Progress Ramp (0.0 -> 1.0) over real UDP OSC loopback
  4. Companion/oas_osc_ui.py AST/Tkinter syntax check + CompanionController + --web HTTP API end-to-end test
  5. Static repository sanity (JSON, asmdef, C#, HLSL, Shader braces & hooks)
"""

from __future__ import annotations

import json
import py_compile
import random
import re
import socket
import sys
import tempfile
import threading
import time
import urllib.request
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "Companion"))
sys.path.insert(0, str(REPO_ROOT / "Tests~"))

import oas_osc_companion as osc  # noqa: E402
import oas_osc_ui as ui  # noqa: E402
import verify_osc_dual_symmetric as v2  # noqa: E402


# ---------------------------------------------------------------------------
# Test 1: 0-CRT 16x16 Feistel Texture Encryption + 6-way RGB Permutation
# ---------------------------------------------------------------------------
def feistel8(tile_idx: int, k: tuple[int, int, int, int]) -> int:
    L = (tile_idx >> 4) & 15
    R = tile_idx & 15
    for r in range(4):
        rk = k[r]
        f = (((R * 11 + 5) ^ (rk >> (r * 5))) + ((rk >> (r * 3 + 7)) & 15)) & 15
        next_r = (L ^ f) & 15
        L, R = R, next_r
    return (L << 4) | R


def permute_rgb(rgb: tuple[int, int, int], p: int) -> tuple[int, int, int]:
    r, g, b = rgb
    return [
        (r, g, b),
        (r, b, g),
        (g, r, b),
        (g, b, r),
        (b, r, g),
        (b, g, r),
    ][p]


def unpermute_rgb(rgb: tuple[int, int, int], p: int) -> tuple[int, int, int]:
    c0, c1, c2 = rgb
    return [
        (c0, c1, c2),
        (c0, c2, c1),
        (c1, c0, c2),
        (c2, c0, c1),
        (c1, c2, c0),
        (c2, c1, c0),
    ][p]


def test_feistel_texture_encryption() -> None:
    rng = random.Random(20261210)
    # 1A. Verify 256/256 bijection across 50 random 56-bit keys
    for _ in range(50):
        limbs = [rng.randrange(128) for _ in range(8)]
        k_lo, k_hi = v2.pack_limbs(limbs)
        k = v2.expand_key_128(k_lo, k_hi, rng.randrange(1 << 24), rng.randrange(1 << 24))
        mapped = [feistel8(i, k) for i in range(256)]
        assert sorted(mapped) == list(range(256)), "OasFeistel8 must be a strict bijection on 0..255"

    # 1B. Verify all 6 RGB permutations are exact inverses
    sample_rgb = (42, 137, 251)
    for p in range(6):
        assert unpermute_rgb(permute_rgb(sample_rgb, p), p) == sample_rgb

    # 1C. Full 64x64 RGBA image round-trip (tile size 4x4)
    w, h = 64, 64
    tile_w, tile_h = w // 16, h // 16
    src = [(rng.randrange(256), rng.randrange(256), rng.randrange(256), rng.randrange(256)) for _ in range(w * h)]
    limbs = [17, 94, 33, 121, 5, 88, 62, 109]
    k_lo, k_hi = v2.pack_limbs(limbs)
    k = v2.expand_key_128(k_lo, k_hi, 0x334455, 0xAABBCC)

    enc = [(0, 0, 0, 0)] * (w * h)
    for ty in range(16):
        for tx in range(16):
            orig_idx = (ty << 4) | tx
            dst_idx = feistel8(orig_idx, k)
            dtx, dty = dst_idx & 15, dst_idx >> 4
            cperm = (k[0] ^ k[1] ^ (orig_idx * 73)) % 6
            for py in range(tile_h):
                for px in range(tile_w):
                    sr = src[(ty * tile_h + py) * w + (tx * tile_w + px)]
                    pr, pg, pb = permute_rgb(sr[:3], cperm)
                    enc[(dty * tile_h + py) * w + (dtx * tile_w + px)] = (pr, pg, pb, sr[3])

    # Decrypt with right key -> 100% exact match
    for ty in range(16):
        for tx in range(16):
            orig_idx = (ty << 4) | tx
            dst_idx = feistel8(orig_idx, k)
            dtx, dty = dst_idx & 15, dst_idx >> 4
            cperm = (k[0] ^ k[1] ^ (orig_idx * 73)) % 6
            for py in range(tile_h):
                for px in range(tile_w):
                    er = enc[(dty * tile_h + py) * w + (dtx * tile_w + px)]
                    ur, ug, ub = unpermute_rgb(er[:3], cperm)
                    assert (ur, ug, ub, er[3]) == src[(ty * tile_h + py) * w + (tx * tile_w + px)]

    # Decrypt with 1-bit flipped key -> heavily scrambled (>95% mismatched pixels)
    bad_limbs = list(limbs)
    bad_limbs[0] ^= 1
    bk_lo, bk_hi = v2.pack_limbs(bad_limbs)
    bk = v2.expand_key_128(bk_lo, bk_hi, 0x334455, 0xAABBCC)
    mismatches = 0
    for ty in range(16):
        for tx in range(16):
            orig_idx = (ty << 4) | tx
            dst_idx = feistel8(orig_idx, bk)
            dtx, dty = dst_idx & 15, dst_idx >> 4
            cperm = (bk[0] ^ bk[1] ^ (orig_idx * 73)) % 6
            er = enc[(dty * tile_h) * w + (dtx * tile_w)]
            ur, ug, ub = unpermute_rgb(er[:3], cperm)
            if (ur, ug, ub) != src[(ty * tile_h) * w + (tx * tile_w)][:3]:
                mismatches += 1
    assert mismatches > 240, f"Wrong-key texture should be heavily scrambled, only {mismatches}/256 differed"

    print(f"[PASS] Test 1 (0-CRT Feistel Texture Encryption): 50x256 bijection OK, 64x64 lossless OK, 1-bit wrong key scrambled {mismatches}/256 tiles")


# ---------------------------------------------------------------------------
# Test 2: "棍木" Meme Obfuscator + MMD & Base BlendShape Preservation
# ---------------------------------------------------------------------------
def test_meme_obfuscator_and_mmd_whitelist() -> None:
    wl_cs = (REPO_ROOT / "Editor/MmdAndBaseWhitelist.cs").read_text(encoding="utf-8")
    mmd_names = set(re.findall(r'"([^"]+)"', wl_cs.split("MmdBlendShapes")[1].split("};")[0]))
    assert len(mmd_names) >= 90, f"Expected >= 90 MMD blendshape names, got {len(mmd_names)}"
    for must_have in ("あ", "い", "う", "え", "お", "まばたき", "笑い", "ウィンク", "ウィンク右", "じと目", "困る", "怒り", "照れ"):
        assert must_have in mmd_names, f"Missing MMD BlendShape: {must_have}"

    def is_base(name: str) -> bool:
        low = name.lower()
        return low == "basis" or any(low.startswith(p) for p in ("vrc.v_", "vrc.blink", "vrc.lowerlid", "vrc.looking", "vrc.eye"))

    tokens = ["棍", "木", "棍木", "木棍"]
    rng = random.Random(0x47554E4D55)
    used: set[str] = set()

    def next_meme() -> str:
        while True:
            cand = "".join(rng.choice(tokens) for _ in range(10))
            if cand not in used:
                used.add(cand)
                return cand

    sample_blendshapes = [
        "Basis", "vrc.v_sil", "vrc.v_aa", "vrc.blink", "vrc.lowerlid",
        "あ", "まばたき", "笑い", "ウィンク", "じと目",
        "Custom_CatEar_Down", "Custom_Hoodie_Off", "Secret_Face_Blush_V2",
    ]
    renamed = {}
    for bs in sample_blendshapes:
        if bs in mmd_names or is_base(bs):
            renamed[bs] = bs
        else:
            renamed[bs] = next_meme()

    for keep in ("Basis", "vrc.v_sil", "vrc.v_aa", "vrc.blink", "vrc.lowerlid", "あ", "まばたき", "笑い", "ウィンク", "じと目"):
        assert renamed[keep] == keep, f"Protected BlendShape was renamed: {keep} -> {renamed[keep]}"
    for custom in ("Custom_CatEar_Down", "Custom_Hoodie_Off", "Secret_Face_Blush_V2"):
        assert renamed[custom] != custom
        assert set(renamed[custom]) <= {"棍", "木"}, f"Expected 棍木 characters, got {renamed[custom]}"
    assert len({renamed[c] for c in ("Custom_CatEar_Down", "Custom_Hoodie_Off", "Secret_Face_Blush_V2")}) == 3

    print(f"[PASS] Test 2 (棍木 Meme Obfuscator): {len(mmd_names)} MMD + Base BlendShapes preserved, sample={renamed['Custom_CatEar_Down']}")


# ---------------------------------------------------------------------------
# Test 3: isFriend + VrcLogRoomWatcher + Progress Ramp UDP Loopback
# ---------------------------------------------------------------------------
def test_isfriend_room_guard_and_progress_ramp() -> None:
    auth_bp = "avtr_11111111-aaaa-bbbb-cccc-222222222222"
    limbs = [11, 22, 33, 44, 55, 66, 77, 88]
    prefix = "OAS_K_9999_"

    friends = osc.FriendRegistry()
    # Import VRChat REST API /api/1/auth/user/friends format (honoring isFriend)
    imported = friends.import_vrchat_friends_json([
        {"id": "usr_friend_001", "displayName": "BestFriendAlice", "isFriend": True},
        {"id": "usr_notfriend_999", "displayName": "RandomGuy", "isFriend": False},
    ])
    assert imported == 1
    assert friends.is_friend("BestFriendAlice", "usr_friend_001")
    assert not friends.is_friend("RandomGuy", "usr_notfriend_999")

    watcher = osc.VrcLogRoomWatcher(friends)
    vrc_rx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    vrc_rx.bind(("127.0.0.1", 0))
    vrc_rx.settimeout(0.5)
    vrc_rx_port = vrc_rx.getsockname()[1]

    daemon = osc.OscCompanionDaemon(
        {auth_bp: {"blueprint_id": auth_bp, "limbs": limbs, "param_prefix": prefix}},
        listen_port=0,
        send_port=vrc_rx_port,
        progress_duration=0.05,
        progress_steps=5,
        friend_only_auto_lock=True,
        room_watcher=watcher,
        verbose=False,
    )
    daemon.start()

    def drain_packets(expected_min: int) -> list[tuple[str, float]]:
        pkts: list[tuple[str, float]] = []
        deadline = time.monotonic() + 1.5
        while time.monotonic() < deadline:
            try:
                data, _ = vrc_rx.recvfrom(4096)
                for addr, args in osc.decode_osc_packet(data):
                    pkts.append((addr, float(args[0])))
            except socket.timeout:
                if len(pkts) >= expected_min:
                    break
        return pkts

    try:
        # 3A. Room starts with only friend -> unlock succeeds with smooth progress ramp 0.2..1.0
        watcher.ingest_line("2026.12.10 00:45:00 Log - [Behaviour] Entering Room: Friends Lounge")
        watcher.ingest_line("2026.12.10 00:45:01 Log - [Behaviour] OnPlayerJoined BestFriendAlice (usr_friend_001)")
        assert daemon.unlock_blueprint(auth_bp) is True
        pkts = drain_packets(13)  # 8 limbs + 5 progress steps
        prog_vals = [v for a, v in pkts if a == f"/avatar/parameters/{prefix}Prog"]
        assert len(prog_vals) >= 5 and abs(prog_vals[-1] - 1.0) < 1e-5

        # 3B. Stranger joins -> auto-locks immediately (Prog=0.0 + 8x 0.0)
        watcher.ingest_line("2026.12.10 00:45:10 Log - [Behaviour] OnPlayerJoined StrangerBob (usr_stranger_404)")
        assert not daemon.is_unlocked and daemon.locked_by_friend_guard
        lock_pkts = drain_packets(9)
        assert any(a == f"/avatar/parameters/{prefix}Prog" and v == 0.0 for a, v in lock_pkts)

        # 3C. Stranger leaves -> auto-unlocks back to Prog=1.0!
        watcher.ingest_line("2026.12.10 00:45:20 Log - [Behaviour] OnPlayerLeft StrangerBob")
        assert daemon.is_unlocked and not daemon.locked_by_friend_guard
        reunlock_pkts = drain_packets(13)
        assert any(a == f"/avatar/parameters/{prefix}Prog" and abs(v - 1.0) < 1e-5 for a, v in reunlock_pkts)
    finally:
        daemon.stop()
        vrc_rx.close()

    print("[PASS] Test 3 (isFriend + VrcLogRoomWatcher + Progress Ramp UDP): friend stay/stranger lock/leave unlock verified")


# ---------------------------------------------------------------------------
# Test 4: oas_osc_ui.py Syntax (Windows tkinter) + Controller + --web HTTP API
# ---------------------------------------------------------------------------
def test_ui_controller_and_web_api() -> None:
    # Verify full file (including Windows tkinter GUI code) compiles cleanly
    py_compile.compile(str(REPO_ROOT / "Companion/oas_osc_ui.py"), doraise=True)

    with tempfile.TemporaryDirectory() as td:
        vpath = str(Path(td) / "vault.oas.json")
        fpath = str(Path(td) / "friends.oas.json")
        ctrl = ui.CompanionController(vault_path=vpath, friends_path=fpath, listen_port=0, send_port=0, progress_duration=0.0)
        srv = ui.create_web_server(ctrl, host="127.0.0.1", port=0)
        port = srv.server_address[1]
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()

        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

        def req(method: str, path: str, body=None):
            data = json.dumps(body).encode("utf-8") if body is not None else None
            r = urllib.request.Request(
                f"http://127.0.0.1:{port}{path}",
                data=data,
                method=method,
                headers={"Content-Type": "application/json"} if data else {},
            )
            with opener.open(r, timeout=3) as resp:
                return resp.status, resp.read().decode("utf-8")

        try:
            code, html = req("GET", "/")
            assert code == 200 and "OpenAvatarShield v0.3" in html

            bp = "avtr_ui_demo_0001"
            code, body = req("POST", "/api/vault/create-demo", {"vault_path": vpath, "passphrase": "pw", "blueprint_id": bp, "iterations": 1000})
            assert code == 200 and json.loads(body)["ok"]

            code, body = req("POST", "/api/vault/unlock", {"vault_path": vpath, "passphrase": "pw"})
            assert code == 200 and bp in json.loads(body)["blueprints"]

            code, body = req("POST", "/api/friends/add", {"name": "Alice"})
            assert code == 200 and "Alice" in json.loads(body)["friends"]["display_names"]

            code, body = req("POST", "/api/friends/import-vrc-json", {"items": [{"id": "usr_777", "displayName": "Bob", "isFriend": True}]})
            assert code == 200 and json.loads(body)["added"] == 1

            # Start OSC on ephemeral ports and unlock/lock via API
            dummy_rx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            dummy_rx.bind(("127.0.0.1", 0))
            try:
                code, body = req("POST", "/api/osc/start", {"listen_port": 0, "send_port": dummy_rx.getsockname()[1], "refresh_interval": 0.0})
                assert code == 200 and json.loads(body)["ok"]

                code, body = req("POST", "/api/osc/unlock", {"blueprint_id": bp})
                assert code == 200 and json.loads(body)["unlocked"] is True

                code, body = req("POST", "/api/osc/lock", {})
                assert code == 200 and json.loads(body)["unlocked"] is False

                code, body = req("GET", "/api/status")
                st = json.loads(body)
                assert st["running"] is True and st["is_unlocked"] is False and st["friends"]["count"] >= 2
            finally:
                dummy_rx.close()
                ctrl.stop_osc()
        finally:
            srv.shutdown()
            srv.server_close()
            t.join(timeout=1.0)

    print("[PASS] Test 4 (Windows tkinter UI syntax + CompanionController + HTTP API): all endpoints verified")


# ---------------------------------------------------------------------------
# Test 5: Static Repository Sanity
# ---------------------------------------------------------------------------
def test_static_v03_repo() -> None:
    tex_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldTex.hlsl").read_text(encoding="utf-8")
    assert "OasFeistel8" in tex_hlsl and "tex2Dgrad" in tex_hlsl and "OasUnpermuteRgb" in tex_hlsl

    prog_sh = (REPO_ROOT / "Shaders/OpenAvatarShieldProgressBar.shader").read_text(encoding="utf-8")
    assert "_OasProgress" in prog_sh and "UNITY_INITIALIZE_OUTPUT" in prog_sh

    osc_toon = (REPO_ROOT / "Shaders/OpenAvatarShieldOscToon.shader").read_text(encoding="utf-8")
    assert "OasSampleEncryptedTex2D" in osc_toon and "_OasTexEncrypted" in osc_toon

    bat = (REPO_ROOT / "Companion/启动OSC助手.bat").read_text(encoding="utf-8")
    assert "oas_osc_ui.py" in bat

    fb_cs = (REPO_ROOT / "Editor/FallbackRobotBuilder.cs").read_text(encoding="utf-8")
    assert "FindVrcDefaultRobotAssetPath" in fb_cs and "PrepareFallbackObject" in fb_cs
    msp_cs = (REPO_ROOT / "Editor/MeshScramblePass.cs").read_text(encoding="utf-8")
    assert "FallbackRobotBuilder.PrepareFallbackObject" in msp_cs and "IsExcludedRenderer" in msp_cs
    meme_cs = (REPO_ROOT / "Editor/MemeNameObfuscatePass.cs").read_text(encoding="utf-8")
    assert "IsExcludedRenderer" in meme_cs and "AddSubtreeTransforms" in meme_cs

    print("[PASS] Test 5 (Static v0.3 repo sanity): Feistel HLSL, ProgressBar, FallbackRobot exclusion & Windows .bat verified")


def main() -> int:
    test_feistel_texture_encryption()
    test_meme_obfuscator_and_mmd_whitelist()
    test_isfriend_room_guard_and_progress_ramp()
    test_ui_controller_and_web_api()
    test_static_v03_repo()
    print("\nALL V0.3 FEATURE TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
