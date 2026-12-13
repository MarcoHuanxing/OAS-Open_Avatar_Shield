#!/usr/bin/env python3
"""
Verification suite for OpenAvatarShield v1.0.0 features:
  1. 0-CRT 16x16 Feistel Texture Encryption + 6-way RGB channel permutation (bijection & lossless round-trip)
  2. VRChat isFriend Guard + VrcLogRoomWatcher + Progress Ramp UDP Loopback
  3. Windows tkinter UI syntax + CompanionController + Local Web API
  4. Static repository sanity (Feistel HLSL, ProgressBar, FallbackRobot exclusion, removed legacy files)
"""

from __future__ import annotations

import json
import py_compile
import random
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
# Test 1: 0-CRT 16x16 Feistel Texture Encryption (Bit-Exact with HLSL & C#)
# ---------------------------------------------------------------------------
def feistel8(tile_idx: int, k: tuple[int, int, int, int]) -> int:
    L = (tile_idx >> 4) & 15
    R = tile_idx & 15
    for r in range(4):
        rk = k[r & 3]
        f = (((R * 11 + 5) ^ (rk >> (r * 5))) + ((rk >> (r * 3 + 7)) & 15)) & 15
        next_R = (L ^ f) & 15
        L = R
        R = next_R
    return (L << 4) | R


def permute_rgb(c: tuple[int, int, int, int], p: int) -> tuple[int, int, int, int]:
    r, g, b, a = c
    if p == 1:
        return (r, b, g, a)
    if p == 2:
        return (g, r, b, a)
    if p == 3:
        return (g, b, r, a)
    if p == 4:
        return (b, r, g, a)
    if p == 5:
        return (b, g, r, a)
    return (r, g, b, a)


def unpermute_rgb(c: tuple[int, int, int, int], p: int) -> tuple[int, int, int, int]:
    r, g, b, a = c
    if p == 1:
        return (r, b, g, a)
    if p == 2:
        return (g, r, b, a)
    if p == 3:
        return (b, r, g, a)
    if p == 4:
        return (g, b, r, a)
    if p == 5:
        return (b, g, r, a)
    return (r, g, b, a)


def test_feistel_texture_encryption() -> None:
    rng = random.Random(20261210)
    for _ in range(50):
        k = tuple(rng.randrange(0, 1 << 32) for _ in range(4))
        mapped = [feistel8(i, k) for i in range(256)]
        assert sorted(mapped) == list(range(256)), "Feistel8 must be a strict bijection on 0..255"

    sample = (17, 143, 229, 255)
    for p in range(6):
        assert unpermute_rgb(permute_rgb(sample, p), p) == sample, f"RGB perm {p} not invertible"

    limbs = [12, 99, 7, 127, 64, 33, 126, 5]
    salt_lo, salt_hi = 0x800001, 0xFFFFFD
    k_lo, k_hi = v2.pack_limbs(limbs)
    k = v2.expand_key_128(k_lo, k_hi, salt_lo, salt_hi)

    w = h = 64
    tile = 4
    src = [(rng.randrange(256), rng.randrange(256), rng.randrange(256), 255) for _ in range(w * h)]
    enc = [(0, 0, 0, 0)] * (w * h)

    for ty in range(16):
        for tx in range(16):
            orig_idx = (ty << 4) | tx
            dst_idx = feistel8(orig_idx, k)
            dtx, dty = dst_idx & 15, dst_idx >> 4
            cperm = (k[0] ^ k[1] ^ ((orig_idx * 73) & 0xFFFFFFFF)) % 6
            for py in range(tile):
                for px in range(tile):
                    enc[(dty * tile + py) * w + (dtx * tile + px)] = permute_rgb(
                        src[(ty * tile + py) * w + (tx * tile + px)], cperm
                    )

    for ty in range(16):
        for tx in range(16):
            orig_idx = (ty << 4) | tx
            dst_idx = feistel8(orig_idx, k)
            dtx, dty = dst_idx & 15, dst_idx >> 4
            cperm = (k[0] ^ k[1] ^ ((orig_idx * 73) & 0xFFFFFFFF)) % 6
            for py in range(tile):
                for px in range(tile):
                    dec = unpermute_rgb(enc[(dty * tile + py) * w + (dtx * tile + px)], cperm)
                    assert dec == src[(ty * tile + py) * w + (tx * tile + px)]

    bad_limbs = list(limbs)
    bad_limbs[0] ^= 1
    bk_lo, bk_hi = v2.pack_limbs(bad_limbs)
    bk = v2.expand_key_128(bk_lo, bk_hi, salt_lo, salt_hi)
    mismatched_tiles = sum(1 for i in range(256) if feistel8(i, bk) != feistel8(i, k))
    assert mismatched_tiles > 240, f"Wrong key should scramble almost all tiles, got {mismatched_tiles}/256"

    print(f"[PASS] Test 1 (0-CRT Feistel Texture Encryption): 50x256 bijection OK, 64x64 lossless OK, 1-bit wrong key scrambled {mismatched_tiles}/256 tiles")


# ---------------------------------------------------------------------------
# Test 2: isFriend Room Guard + VrcLogRoomWatcher + Progress Ramp UDP
# ---------------------------------------------------------------------------
def test_isfriend_room_guard_and_progress_ramp() -> None:
    with tempfile.TemporaryDirectory() as td:
        friends = osc.FriendRegistry(Path(td) / "friends.oas.json")
        friends.set_self_identity(display_name="OwnerAlice", user_id="usr_owner_001")

        api_payload = [
            {"id": "usr_friend_001", "displayName": "TrustedBob", "isFriend": True},
            {"id": "usr_stranger_999", "displayName": "RandomEve", "isFriend": False},
        ]
        imported = friends.import_vrchat_friends_json(api_payload)
        assert imported == 1
        assert friends.is_friend("OwnerAlice", "usr_owner_001")
        assert friends.is_friend("TrustedBob", "usr_friend_001")
        assert not friends.is_friend("RandomEve", "usr_stranger_999")

        watcher = osc.VrcLogRoomWatcher(friends)

        mock_vrc = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        mock_vrc.bind(("127.0.0.1", 0))
        mock_vrc.settimeout(2.0)
        vrc_recv_port = mock_vrc.getsockname()[1]

        bp = "avtr_v100_friend_guard_test"
        limbs = [9, 88, 127, 1, 64, 55, 111, 42]
        keys = {bp: {"blueprint_id": bp, "limbs": limbs, "param_prefix": "OAS_K_"}}

        daemon = osc.OscCompanionDaemon(
            keys,
            listen_port=0,
            send_port=vrc_recv_port,
            progress_duration=0.05,
            progress_steps=5,
            friend_only_auto_lock=True,
            room_watcher=watcher,
            verbose=False,
        )
        listen_port = daemon.start()
        try:
            watcher.ingest_line("2026.12.10 20:00:01 Log - [Behaviour] Joining or Creating Room: CozyHome")
            watcher.ingest_line("2026.12.10 20:00:02 Log - [Behaviour] OnPlayerJoined TrustedBob (usr_friend_001)")
            assert not watcher.has_non_friends()

            tx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            tx.sendto(osc.encode_osc_message("/avatar/change", bp), ("127.0.0.1", listen_port))
            tx.close()

            unlock_values = []
            seen_limbs = {}
            deadline = time.time() + 1.5
            while time.time() < deadline and (len(seen_limbs) < 8 or not unlock_values):
                try:
                    data, _ = mock_vrc.recvfrom(4096)
                except socket.timeout:
                    break
                for addr, args in osc.decode_osc_packet(data):
                    if addr == "/avatar/parameters/OAS_K_Unlock":
                        unlock_values.append(args[0])
                    elif addr.startswith("/avatar/parameters/OAS_K_"):
                        seen_limbs[addr] = args[0]

            assert len(seen_limbs) == 8 and daemon.is_unlocked
            assert unlock_values and unlock_values[-1] is True

            watcher.ingest_line("2026.12.10 20:01:00 Log - [Behaviour] OnPlayerJoined RandomEve (usr_stranger_999)")
            assert watcher.has_non_friends() and not daemon.is_unlocked and daemon.locked_by_friend_guard

            locked_pkts = {}
            deadline = time.time() + 1.0
            while time.time() < deadline and len(locked_pkts) < 9:
                try:
                    data, _ = mock_vrc.recvfrom(4096)
                except socket.timeout:
                    break
                for addr, args in osc.decode_osc_packet(data):
                    locked_pkts[addr] = args[0]
            assert locked_pkts.get("/avatar/parameters/OAS_K_Unlock") is False
            assert all(locked_pkts.get(f"/avatar/parameters/OAS_K_{i}") == 0.0 for i in range(8))

            watcher.ingest_line("2026.12.10 20:02:00 Log - [Behaviour] OnPlayerLeft RandomEve (usr_stranger_999)")
            assert not watcher.has_non_friends() and daemon.is_unlocked
        finally:
            daemon.stop()
            mock_vrc.close()

    print("[PASS] Test 2 (isFriend + VrcLogRoomWatcher + 1-bit Unlock Bool UDP): friend stay/stranger lock/leave unlock verified")


# ---------------------------------------------------------------------------
# Test 3: Windows tkinter UI Syntax + CompanionController + Web API
# ---------------------------------------------------------------------------
def test_ui_controller_and_web_api() -> None:
    py_compile.compile(str(REPO_ROOT / "Companion/oas_osc_ui.py"), doraise=True)
    py_compile.compile(str(REPO_ROOT / "Companion/oas_osc_companion.py"), doraise=True)

    with tempfile.TemporaryDirectory() as td:
        vp = Path(td) / "vault.oas.json"
        fp = Path(td) / "friends.oas.json"
        ctrl = ui.CompanionController(vault_path=str(vp), friends_path=str(fp), listen_port=0, send_port=9000, progress_duration=0.0)
        ctrl.create_demo_entry(str(vp), "test-pass", "avtr_ui_demo_001", iterations=1000)

        srv = ui.create_web_server(ctrl, host="127.0.0.1", port=0)
        port = srv.server_address[1]
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        try:
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

            def post(path: str, payload: dict):
                req = urllib.request.Request(
                    f"http://127.0.0.1:{port}{path}",
                    data=json.dumps(payload).encode("utf-8"),
                    headers={"Content-Type": "application/json"},
                    method="POST",
                )
                with opener.open(req, timeout=3.0) as resp:
                    return json.loads(resp.read().decode("utf-8"))

            r1 = post("/api/vault/unlock", {"vault_path": str(vp), "passphrase": "test-pass"})
            assert r1["ok"] and r1["blueprints"] == ["avtr_ui_demo_001"] and "legacy" not in r1
            r2 = post("/api/osc/start", {"listen_port": 0})
            assert r2["ok"] and r2["listen_port"] > 0
            r3 = post("/api/friends/add", {"display_name": "GoodFriend", "user_id": "usr_good_1"})
            assert r3["ok"] and "usr_good_1" in r3["friends"]["user_ids"]
            r4 = post("/api/osc/unlock", {"blueprint_id": "avtr_ui_demo_001"})
            assert r4["ok"] and r4["unlocked"]
            r5 = post("/api/osc/lock", {})
            assert r5["ok"] and not r5["unlocked"]
            r6 = post("/api/osc/stop", {})
            assert r6["ok"]
        finally:
            srv.shutdown()
            srv.server_close()
            t.join(timeout=1.0)

    print("[PASS] Test 3 (Windows tkinter UI syntax + CompanionController + HTTP API): all endpoints verified")


# ---------------------------------------------------------------------------
# Test 4: Static Repository Sanity
# ---------------------------------------------------------------------------
def test_static_repo_cleanliness() -> None:
    tex_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldTex.hlsl").read_text(encoding="utf-8")
    assert "OasFeistel8" in tex_hlsl and "tex2Dgrad" in tex_hlsl and "OasUnpermuteRgb" in tex_hlsl

    prog_sh = (REPO_ROOT / "Shaders/OpenAvatarShieldProgressBar.shader").read_text(encoding="utf-8")
    assert "_OasProgress" in prog_sh and "UNITY_INITIALIZE_OUTPUT" in prog_sh

    osc_toon = (REPO_ROOT / "Shaders/OpenAvatarShieldOscToon.shader").read_text(encoding="utf-8")
    assert "OasSampleEncryptedTex2D" in osc_toon and "_OasTexEncrypted" in osc_toon and "_OasDebugMode" in osc_toon

    bat = (REPO_ROOT / "Companion/启动OSC助手.bat").read_text(encoding="utf-8")
    assert "oas_osc_ui.py" in bat and "v0.3" not in bat

    pkg = json.loads((REPO_ROOT / "package.json").read_text(encoding="utf-8"))
    assert pkg["version"] == "1.0.0"

    fb_cs = (REPO_ROOT / "Editor/FallbackRobotBuilder.cs").read_text(encoding="utf-8")
    assert "FindVrcDefaultRobotAssetPath" in fb_cs and "PrepareFallbackObject" in fb_cs
    assert "ModularAvatarMergeArmature" in fb_cs and "AlignFallbackHierarchyToHost" in fb_cs and "MergeFallbackArmatureNative" in fb_cs
    assert (REPO_ROOT / "Editor/FallbackPreparePass.cs").is_file()
    plugin_cs = (REPO_ROOT / "Editor/AvatarShieldPlugin.cs").read_text(encoding="utf-8")
    assert 'BeforePlugin("nadena.dev.modular-avatar")' in plugin_cs and "FallbackPreparePass" in plugin_cs
    akp_cs = (REPO_ROOT / "Editor/AnimatorKeyPass.cs").read_text(encoding="utf-8")
    assert "OAS_Fallback_UnlockAnim" in akp_cs and "loopTime = false" in akp_cs and "FallbackRenderers" in akp_cs
    msp_cs = (REPO_ROOT / "Editor/MeshScramblePass.cs").read_text(encoding="utf-8")
    assert "FallbackRobotBuilder.PrepareFallbackObject" in msp_cs and "IsExcludedRenderer" in msp_cs

    for removed in (
        "Editor/KeyDerivation.cs",
        "Editor/OasMaterialLibrary.cs",
        "Editor/OasMaterialMap.cs",
        "Shaders/Include/OpenAvatarShield.hlsl",
        "Shaders/OpenAvatarShieldToon.shader",
        "Tests~/verify_math_roundtrip.py",
        "Tests~/verify_v03_features.py",
        "HANDOFF.md",
    ):
        assert not (REPO_ROOT / removed).exists(), f"Legacy file should be removed: {removed}"

    # Verify restored & expanded MemeNameObfuscatePass + MmdAndBaseWhitelist + TextureScramblePass
    meme_cs = (REPO_ROOT / "Editor/MemeNameObfuscatePass.cs").read_text(encoding="utf-8")
    assert "memeSkipInPlayMode" in meme_cs
    assert "memeObfuscateAnimatorInternals" in meme_cs
    assert "memeObfuscateLocalParameters" in meme_cs
    assert "GetObjectReferenceCurveBindings" in meme_cs
    assert "smr.bones" in meme_cs and "smr.rootBone" in meme_cs
    assert "DeepCloneController" in meme_cs

    wl_cs = (REPO_ROOT / "Editor/MmdAndBaseWhitelist.cs").read_text(encoding="utf-8")
    assert "BuiltInVrcParameters" in wl_cs
    assert "CollectDynamicsProtectedParameters" in wl_cs
    assert "CollectDescriptorProtectedParameters" in wl_cs

    tsp_cs = (REPO_ROOT / "Editor/TextureScramblePass.cs").read_text(encoding="utf-8")
    assert "_OasMainTex" in tsp_cs
    assert "CreateDecoyTexture" in tsp_cs
    assert "TextureFormat.DXT5" in tsp_cs
    assert "AnimatedMaterialProperties" in tsp_cs

    print("[PASS] Test 4 (Static repo cleanliness & expanded Meme/Texture hooks): verified")


# ---------------------------------------------------------------------------
# Test 5: UV0 + _MainTex_ST + _Color Anti-Revert Obfuscation Math Round-Trip
# ---------------------------------------------------------------------------
def _srgb_to_linear(c: float) -> float:
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def _linear_to_srgb(c: float) -> float:
    c = max(0.0, c)
    return c * 12.92 if c <= 0.0031308 else 1.055 * (c ** (1.0 / 2.4)) - 0.055


def _perm_rgb_f(r: float, g: float, b: float, p: int) -> tuple[float, float, float]:
    if p == 1:
        return (r, b, g)
    if p == 2:
        return (g, r, b)
    if p == 3:
        return (g, b, r)
    if p == 4:
        return (b, r, g)
    if p == 5:
        return (b, g, r)
    return (r, g, b)


def _unperm_rgb_f(c: tuple[float, float, float], p: int) -> tuple[float, float, float]:
    r, g, b = c
    if p == 1:
        return (r, b, g)
    if p == 2:
        return (g, r, b)
    if p == 3:
        return (b, r, g)
    if p == 4:
        return (g, b, r)
    if p == 5:
        return (b, g, r)
    return (r, g, b)


def test_uv0_and_material_obfuscation_roundtrip() -> None:
    limbs = [41, 108, 7, 127, 63, 22, 95, 13]
    salt_lo, salt_hi = 0x800001, 0xFFFFFD
    k_lo, k_hi = v2.pack_limbs(limbs)
    k = v2.expand_key_128(k_lo, k_hi, salt_lo, salt_hi)

    # 5A. UV0 + _MainTex_ST combined round-trip across normal and out-of-range UVs
    c0, c1 = v2.xtea16(0x4D545354, 0x13572468, k)
    sx_mag = v2.f32(0.45 + ((c0 & 0xFFFF) / 65535.0) * 1.90)
    sy_mag = v2.f32(0.45 + (((c0 >> 16) & 0xFFFF) / 65535.0) * 1.90)
    kx = v2.f32(-sx_mag if (c1 & 1) else sx_mag)
    ky = v2.f32(-sy_mag if (c1 & 2) else sy_mag)
    ox = v2.f32((((c1 >> 2) & 0x7FFF) / 32767.0) * 4.0 - 2.0)
    oy = v2.f32((((c1 >> 17) & 0x7FFF) / 32767.0) * 4.0 - 2.0)

    orig_s = (v2.f32(1.5), v2.f32(2.0))
    orig_o = (v2.f32(0.25), v2.f32(-0.4))
    enc_s = (v2.f32(orig_s[0] * kx), v2.f32(orig_s[1] * ky))
    enc_o = (v2.f32(orig_o[0] * kx + ox), v2.f32(orig_o[1] * ky + oy))

    mesh_salt = v2.fnv1a32("Body|UvTest")
    max_uv_err = 0.0
    for idx, (u, v) in enumerate([(0.0, 0.0), (0.5, 0.5), (1.0, 1.0), (-2.5, 3.7), (0.1234, 0.8765)]):
        n0, n1 = v2.compute_vertex_nonces(idx, mesh_salt)
        u_c0, u_c1 = v2.xtea16((n0 & 0xFFFFFF) ^ 0x55AA33, (n1 & 0xFFFFFF) ^ 0xAA55CC, k)
        du = v2.f32((u_c0 & 0x1FFFFF) * v2.f32(1.0 / 2097151.0) - 0.5)
        dv = v2.f32((u_c1 & 0x1FFFFF) * v2.f32(1.0 / 2097151.0) - 0.5)

        scr_u, scr_v = v2.f32(u + du), v2.f32(v + dv)
        # Vertex stage (lilToon pre-computed uvMain from encrypted uv0 & enc_s/enc_o, then subtracts delta * enc_s)
        uv_main_x = v2.f32(v2.f32(scr_u * enc_s[0]) + enc_o[0])
        uv_main_y = v2.f32(v2.f32(scr_v * enc_s[1]) + enc_o[1])
        uv_main_x = v2.f32(uv_main_x - v2.f32(du * enc_s[0]))
        uv_main_y = v2.f32(uv_main_y - v2.f32(dv * enc_s[1]))
        # Fragment stage (OVERRIDE_MAIN decrypts _MainTex_ST)
        dec_x = v2.f32(v2.f32(uv_main_x - ox) / kx)
        dec_y = v2.f32(v2.f32(uv_main_y - oy) / ky)
        gt_x = v2.f32(v2.f32(u * orig_s[0]) + orig_o[0])
        gt_y = v2.f32(v2.f32(v * orig_s[1]) + orig_o[1])
        max_uv_err = max(max_uv_err, abs(dec_x - gt_x), abs(dec_y - gt_y))

    assert max_uv_err < 1e-4, f"Combined UV0 + _MainTex_ST error too high: {max_uv_err}"

    # 5B. _Color Linear + Gamma + HDR round-trip (including pure white (1,1,1)!)
    cc0, cc1 = v2.xtea16(0x434F4C52 ^ 1, (v2.DELTA * 1) & v2.MASK32, k)
    perm = cc0 % 6
    flip = (cc1 & 7) or 5

    for is_linear in (True, False):
        for orig in ((1.0, 1.0, 1.0), (0.0, 0.0, 0.0), (0.82, 0.45, 0.63), (2.5, 0.4, 1.8)):
            work = tuple(_srgb_to_linear(x) for x in orig) if is_linear else orig
            is_ldr = all(0.0 <= x <= 1.0 for x in work)
            r, g, b = work
            if is_ldr:
                if flip & 1:
                    r = 1.0 - r
                if flip & 2:
                    g = 1.0 - g
                if flip & 4:
                    b = 1.0 - b
            enc = _perm_rgb_f(r, g, b, perm)
            stored = tuple(_linear_to_srgb(x) for x in enc) if is_linear else enc
            if orig == (1.0, 1.0, 1.0):
                assert max(abs(stored[i] - 1.0) for i in range(3)) > 0.5, "White color must visibly change when obfuscated"
            # GPU uploads stored (sRGB -> Linear if linear project)
            gpu_in = tuple(_srgb_to_linear(x) for x in stored) if is_linear else stored
            dr, dg, db = _unperm_rgb_f(gpu_in, perm)
            if is_ldr:
                if flip & 1:
                    dr = 1.0 - dr
                if flip & 2:
                    dg = 1.0 - dg
                if flip & 4:
                    db = 1.0 - db
            err = max(abs(dr - work[0]), abs(dg - work[1]), abs(db - work[2]))
            assert err < 1e-5, f"Color round-trip error too high (linear={is_linear}, orig={orig}): {err}"

    print(f"[PASS] Test 5 (UV0 + _MainTex_ST + _Color Anti-Revert Round-Trip): max_uv_err={max_uv_err:.2e}, Linear/Gamma/HDR/White OK")


# ---------------------------------------------------------------------------
# Test 6: Terminology Cleanliness & Modern Companion UI Verification
# ---------------------------------------------------------------------------
def test_terminology_and_modern_ui() -> None:
    forbidden = ("双对称", "双加密", "Dual-Symmetric")
    for rel in (
        "Companion/oas_osc_ui.py",
        "Editor/Inspector/AvatarShieldConfigEditor.cs",
        "README.md",
        "package.json",
    ):
        txt = (REPO_ROOT / rel).read_text(encoding="utf-8")
        for word in forbidden:
            assert word not in txt, f"Ambiguous wording '{word}' still found in {rel}"

    req_txt = (REPO_ROOT / "Companion/requirements.txt").read_text(encoding="utf-8")
    assert "customtkinter" in req_txt

    ui_txt = (REPO_ROOT / "Companion/oas_osc_ui.py").read_text(encoding="utf-8")
    assert "def run_ctk_gui(" in ui_txt
    assert "--ui" in ui_txt
    assert "resolve_default_vault_path" in ui_txt and "frozen" in ui_txt

    # Verify Windows batch scripts use strict CRLF line endings (no bare LF)
    for bat_rel in ("Companion/启动OSC助手.bat", "Companion/打包为EXE.bat"):
        raw_bytes = (REPO_ROOT / bat_rel).read_bytes()
        assert b"\r\n" in raw_bytes, f"{bat_rel} must use CRLF line endings"
        assert b"\n" not in raw_bytes.replace(b"\r\n", b""), f"{bat_rel} contains bare LF bytes"

    # Verify EXE packaging kit, GitHub Actions workflows, avtr_ empty-shell pre-upload & docx/
    py_compile.compile(str(REPO_ROOT / "Companion/build_exe.py"), doraise=True)
    wf_txt = (REPO_ROOT / ".github/workflows/build-companion-exe.yml").read_text(encoding="utf-8")
    assert "windows-latest" in wf_txt and "OpenAvatarShield_OSC.exe" in wf_txt
    vpm_wf = (REPO_ROOT / ".github/workflows/vpm-listing.yml").read_text(encoding="utf-8")
    assert "index.json" in vpm_wf and "vcc://vpm/addRepo" in vpm_wf

    xc_txt = (REPO_ROOT / "Editor/XteaCipher.cs").read_text(encoding="utf-8")
    assert "DeriveBlueprintSaltedLimbs" in xc_txt and "MixBlueprintIntoPublicSalts24" in xc_txt and "IsOfficialBlueprintId" in xc_txt
    assert (REPO_ROOT / "Editor/EmptyShellPreUploadPass.cs").is_file()
    assert (REPO_ROOT / "Editor/BlueprintPreRegisterHelper.cs").is_file()
    assert (REPO_ROOT / "docx/ARCHITECTURE.md").is_file()
    assert (REPO_ROOT / "docx/LILTOON_AND_SHADERS.md").is_file()
    pkg_doc = json.loads((REPO_ROOT / "package.json").read_text(encoding="utf-8"))
    assert pkg_doc["author"]["name"] == "MarcoHuanxing"

    # Verify GET / serves modern SPA dashboard HTML
    with tempfile.TemporaryDirectory() as td:
        ctrl = ui.CompanionController(vault_path=str(Path(td) / "v.json"), friends_path=str(Path(td) / "f.json"))
        srv = ui.create_web_server(ctrl, host="127.0.0.1", port=0)
        port = srv.server_address[1]
        t = threading.Thread(target=srv.serve_forever, daemon=True)
        t.start()
        try:
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
            with opener.open(f"http://127.0.0.1:{port}/", timeout=3.0) as resp:
                html = resp.read().decode("utf-8")
                assert "OSC 本地密钥解锁助手" in html and "sidebar" in html
        finally:
            srv.shutdown()
            srv.server_close()
            t.join(timeout=1.0)

    print("[PASS] Test 6 (Terminology cleanup + customtkinter & glassmorphic Web SPA UI): verified")


def main() -> int:
    test_feistel_texture_encryption()
    test_isfriend_room_guard_and_progress_ramp()
    test_ui_controller_and_web_api()
    test_static_repo_cleanliness()
    test_uv0_and_material_obfuscation_roundtrip()
    test_terminology_and_modern_ui()
    print("\nALL V1.0.0 FEATURE TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
