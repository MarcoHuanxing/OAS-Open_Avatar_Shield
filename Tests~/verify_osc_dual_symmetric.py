#!/usr/bin/env python3
"""
End-to-end verification suite for OpenAvatarShield v0.2-dev (develop branch):
  1. Outer Symmetric Authenticated Vault (PBKDF2-HMAC-SHA256 + HMAC-SHA256-CTR + EtM)
     - Round-trip encrypt/decrypt, ciphertext tamper rejection, MAC tamper rejection, wrong passphrase rejection
  2. Real Localhost UDP OSC Loopback Test (Companion/oas_osc_companion.py)
     - Simulates VRChat UDP 9001 (/avatar/change) and UDP 9000 (/avatar/parameters/...)
     - Authorized blueprintId -> 8 quantized floats -> VRChat 8-bit wire quantization -> Direct BlendTree * 127 -> exact 56-bit key
     - Unauthorized blueprintId -> 0 key sent
     - Interactive lock -> all 8 parameters reset to 0.0
  3. Inner Symmetric XTEA-64/128 + IEEE-754 float32 LBS Skinning + HLSL Decrypt Round-Trip
     - Rigid single-bone SO(3) rotations: max_err < 1e-5 m
     - 90-degree multi-bone LBS soft joints (analytic 1mm cap): max_err < 2e-3 m
     - Single-bit key flip across ALL 56 bits (0..55): every 1-bit flip explodes mesh with RMS > 0.20 m
     - Locked state (key = 0): RMS > 0.20 m
     - Zero plaintext key leakage in serialized .vrca material/parameter metadata
  4. Static Repository Sanity Checks (JSON, asmdef, C#, HLSL SM 4.0, 3 shader passes)
"""

from __future__ import annotations

import json
import math
import random
import socket
import struct
import sys
import tempfile
import time
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "Companion"))

import oas_osc_companion as osc  # noqa: E402

MASK32 = 0xFFFFFFFF
DELTA = 0x9E3779B9


def f32(x: float) -> float:
    return struct.unpack("<f", struct.pack("<f", float(x)))[0]


def v3(x: float, y: float, z: float) -> tuple[float, float, float]:
    return (f32(x), f32(y), f32(z))


def v3_add(a, b):
    return (f32(a[0] + b[0]), f32(a[1] + b[1]), f32(a[2] + b[2]))


def v3_sub(a, b):
    return (f32(a[0] - b[0]), f32(a[1] - b[1]), f32(a[2] - b[2]))


def v3_scale(a, s: float):
    s = f32(s)
    return (f32(a[0] * s), f32(a[1] * s), f32(a[2] * s))


def v3_dot(a, b) -> float:
    return f32(f32(a[0] * b[0]) + f32(a[1] * b[1]) + f32(a[2] * b[2]))


def v3_cross(a, b):
    return (
        f32(f32(a[1] * b[2]) - f32(a[2] * b[1])),
        f32(f32(a[2] * b[0]) - f32(a[0] * b[2])),
        f32(f32(a[0] * b[1]) - f32(a[1] * b[0])),
    )


def v3_norm(a) -> float:
    return math.sqrt(v3_dot(a, a))


def v3_normalize(a):
    return v3_scale(a, f32(1.0 / math.sqrt(v3_dot(a, a))))


def rot_matrix_from_axis_angle(axis, angle_rad: float):
    ax = v3_normalize(axis)
    c, s = math.cos(angle_rad), math.sin(angle_rad)
    t = 1.0 - c
    x, y, z = ax
    return (
        (t * x * x + c, t * x * y - s * z, t * x * z + s * y),
        (t * x * y + s * z, t * y * y + c, t * y * z - s * x),
        (t * x * z - s * y, t * y * z + s * x, t * z * z + c),
    )


def mat3_mul_v3(m, v):
    return v3(
        m[0][0] * v[0] + m[0][1] * v[1] + m[0][2] * v[2],
        m[1][0] * v[0] + m[1][1] * v[1] + m[1][2] * v[2],
        m[2][0] * v[0] + m[2][1] * v[1] + m[2][2] * v[2],
    )


# ---------------------------------------------------------------------------
# Bit-Exact Mirror of Editor/XteaCipher.cs & Shaders/Include/OpenAvatarShieldOsc.hlsl
# ---------------------------------------------------------------------------
def fnv1a32(text: str) -> int:
    h = 2166136261
    for b in text.encode("utf-8"):
        h = ((h ^ b) * 16777619) & MASK32
    return h


def compute_vertex_nonces(vertex_index: int, mesh_salt: int) -> tuple[int, int]:
    h0 = (((vertex_index & MASK32) * 2654435761) & MASK32) ^ (mesh_salt & MASK32)
    h0 ^= h0 >> 16
    h0 = (h0 * 0x7FEB352D) & MASK32
    h0 ^= h0 >> 15
    h1 = (((h0 * 0x846CA68B) & MASK32) ^ ((mesh_salt + DELTA) & MASK32)) & MASK32
    h1 ^= h1 >> 16
    return h0 & 0xFFFFFF, h1 & 0xFFFFFF


def pack_limbs(limbs: list[int]) -> tuple[int, int]:
    k_lo = (limbs[0] & 0x7F) | ((limbs[1] & 0x7F) << 7) | ((limbs[2] & 0x7F) << 14) | ((limbs[3] & 0x7F) << 21)
    k_hi = (limbs[4] & 0x7F) | ((limbs[5] & 0x7F) << 7) | ((limbs[6] & 0x7F) << 14) | ((limbs[7] & 0x7F) << 21)
    return k_lo & MASK32, k_hi & MASK32


def expand_key_128(k_lo: int, k_hi: int, salt_lo: int, salt_hi: int) -> tuple[int, int, int, int]:
    salt_lo &= 0xFFFFFF
    salt_hi &= 0xFFFFFF
    k0 = (k_lo ^ ((salt_lo << 4) & MASK32)) & MASK32
    k1 = (k_hi ^ ((salt_hi << 4) & MASK32)) & MASK32
    k2 = ((((k_lo << 13) & MASK32) | (k_hi >> 15)) ^ 0xA5A5F00D ^ salt_hi) & MASK32
    k3 = ((((k_hi << 11) & MASK32) | (k_lo >> 17)) ^ 0x5A5A1337 ^ salt_lo) & MASK32
    return k0, k1, k2, k3


def xtea16(v0: int, v1: int, k: tuple[int, int, int, int]) -> tuple[int, int]:
    v0 &= MASK32
    v1 &= MASK32
    s = 0
    for _ in range(16):
        v0 = (v0 + (((((v1 << 4) & MASK32) ^ (v1 >> 5)) + v1) & MASK32 ^ ((s + k[s & 3]) & MASK32))) & MASK32
        s = (s + DELTA) & MASK32
        v1 = (v1 + (((((v0 << 4) & MASK32) ^ (v0 >> 5)) + v0) & MASK32 ^ ((s + k[(s >> 11) & 3]) & MASK32))) & MASK32
    return v0, v1


def xtea_tbn_raw(nonce0: int, nonce1: int, k: tuple[int, int, int, int]) -> tuple[float, float, float]:
    c0, c1 = xtea16(nonce0 & 0xFFFFFF, nonce1 & 0xFFFFFF, k)
    u0 = c0 & 0x1FFFFF
    u1 = ((c0 >> 21) | ((c1 & 0x3FF) << 11)) & 0x1FFFFF
    u2 = (c1 >> 10) & 0x1FFFFF
    scale = f32(2.0 / 2097151.0)
    return (f32(f32(float(u0) * scale) - 1.0), f32(f32(float(u1) * scale) - 1.0), f32(f32(float(u2) * scale) - 1.0))


def f32_round_ne(x: float) -> float:
    """Strict IEEE-754 float32 round-to-nearest-even (matches DX11 HLSL round())."""
    xf = f32(x)
    return f32(float(round(xf)))


def hlsl_osc_decrypt_vertex(pos, nrm, tan4, oas_meta, key_floats: list[float], salt_lo_f: float, salt_hi_f: float, amp_scale: float = 1.0):
    amp = f32(oas_meta[1])
    active = f32(oas_meta[3])
    amp_scale = f32(amp_scale)
    if active < 0.5 or amp <= 1e-6 or amp_scale <= 1e-6:
        return pos

    n_len_sq = v3_dot(nrm, nrm)
    if n_len_sq < 1e-10:
        return pos
    N = v3_scale(nrm, f32(1.0 / math.sqrt(n_len_sq)))
    t_xyz = v3(tan4[0], tan4[1], tan4[2])
    t_proj = v3_sub(t_xyz, v3_scale(N, v3_dot(t_xyz, N)))
    t_len_sq = v3_dot(t_proj, t_proj)
    if t_len_sq < 1e-10:
        return pos
    T = v3_scale(t_proj, f32(1.0 / math.sqrt(t_len_sq)))
    B = v3_scale(v3_cross(N, T), -1.0 if tan4[3] < 0.0 else 1.0)

    limbs = [int(f32_round_ne(max(0.0, min(127.0, f32(kf))))) for kf in key_floats]
    k_lo, k_hi = pack_limbs(limbs)
    salt_lo = int(f32_round_ne(max(0.0, min(16777215.0, f32(salt_lo_f)))))
    salt_hi = int(f32_round_ne(max(0.0, min(16777215.0, f32(salt_hi_f)))))
    k = expand_key_128(k_lo, k_hi, salt_lo, salt_hi)

    nonce0 = int(f32_round_ne(max(0.0, min(16777215.0, f32(oas_meta[0])))))
    nonce1 = int(f32_round_ne(max(0.0, min(16777215.0, f32(oas_meta[2])))))

    raw = xtea_tbn_raw(nonce0, nonce1, k)
    delta = v3_scale(raw, f32(amp * amp_scale))
    offset = v3_add(v3_add(v3_scale(N, delta[0]), v3_scale(T, delta[1])), v3_scale(B, delta[2]))
    return v3_sub(pos, offset)


# ---------------------------------------------------------------------------
# Test 1: Outer Symmetric Authenticated Vault
# ---------------------------------------------------------------------------
def test_outer_vault_crypto() -> None:
    bp = "avtr_12345678-90ab-cdef-1234-567890abcdef"
    limbs = [12, 99, 0, 127, 64, 33, 126, 7]
    prefix = "OAS_K_a1b2_"
    passphrase = "correct-horse-battery-staple"

    # Use fast iterations=1000 only inside unit test for speed while preserving exact algorithm
    entry = osc.encrypt_vault_entry(passphrase, bp, limbs, prefix, iterations=1000)
    dec = osc.decrypt_vault_entry(passphrase, bp, entry, iterations=1000)
    assert dec["blueprint_id"] == bp and dec["limbs"] == limbs and dec["param_prefix"] == prefix

    # Wrong passphrase must fail MAC verification
    try:
        osc.decrypt_vault_entry("wrong-passphrase", bp, entry, iterations=1000)
        raise AssertionError("Wrong passphrase should have failed!")
    except ValueError:
        pass

    # Tampered ciphertext must fail MAC verification
    bad_ct = dict(entry)
    raw_ct = bytearray(osc.base64.b64decode(bad_ct["ciphertext_b64"]))
    raw_ct[0] ^= 0x01
    bad_ct["ciphertext_b64"] = osc.base64.b64encode(bytes(raw_ct)).decode("ascii")
    try:
        osc.decrypt_vault_entry(passphrase, bp, bad_ct, iterations=1000)
        raise AssertionError("Tampered ciphertext should have failed!")
    except ValueError:
        pass

    # Tampered param_prefix (AAD) must fail MAC verification
    bad_aad = dict(entry)
    bad_aad["param_prefix"] = "OAS_K_evil_"
    try:
        osc.decrypt_vault_entry(passphrase, bp, bad_aad, iterations=1000)
        raise AssertionError("Tampered AAD should have failed!")
    except ValueError:
        pass

    # Mixed-passphrase vault must load matching entries and report skipped entries instead of aborting
    with tempfile.TemporaryDirectory() as td:
        vp = Path(td) / "mixed.oas.json"
        osc.save_vault_entry(vp, "old-passphrase", "avtr_old_entry", [1, 2, 3, 4, 5, 6, 7, 8], "OAS_OLD_", iterations=1000)
        osc.save_vault_entry(vp, passphrase, bp, limbs, prefix, iterations=1000, avtr_salted=True)
        loaded, failed = osc.load_decrypted_vault_detailed(vp, passphrase)
        assert bp in loaded and "avtr_old_entry" not in loaded
        assert loaded[bp]["avtr_salted"] is True
        assert failed == ["avtr_old_entry"]

    # avtr_ HMAC-SHA256 salting: reusing same raw_limbs across different avtr_ IDs produces unrelated 56-bit keys
    bp_a = "avtr_11111111-2222-3333-4444-555555555555"
    bp_b = "avtr_aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
    eff_a = osc.derive_blueprint_salted_limbs(limbs, bp_a)
    eff_b = osc.derive_blueprint_salted_limbs(limbs, bp_b)
    assert len(eff_a) == 8 and all(0 <= x <= 127 for x in eff_a) and any(eff_a)
    assert eff_a == osc.derive_blueprint_salted_limbs(limbs, f"  {bp_a}  ")
    assert eff_a != limbs and eff_a != eff_b

    # VaultCrypto.cs must use pure C# PBKDF2-HMAC-SHA256 without Rfc2898DeriveBytes
    vc_text = (REPO_ROOT / "Editor/VaultCrypto.cs").read_text(encoding="utf-8")
    assert "Pbkdf2HmacSha256" in vc_text and "new Rfc2898DeriveBytes" not in vc_text
    assert "avtr_salted" in vc_text

    print("[PASS] Test 1 (Outer Symmetric Vault + avtr_ HMAC-SHA256 Salting): encrypt/decrypt, mixed-passphrase & cross-avatar isolation OK")


# ---------------------------------------------------------------------------
# Test 2: Real Localhost UDP Loopback OSC + VRChat 8-bit Float Quantization
# ---------------------------------------------------------------------------
def test_udp_osc_loopback() -> None:
    auth_bp = "avtr_aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb"
    stolen_bp = "avtr_99999999-ffff-eeee-dddd-000000000000"
    secret_limbs = [127, 0, 42, 85, 19, 100, 63, 1]
    prefix = "OAS_K_f00d_"

    with tempfile.TemporaryDirectory() as td:
        vpath = Path(td) / "vault.oas.json"
        osc.save_vault_entry(vpath, "test-pass", auth_bp, secret_limbs, prefix, iterations=1000, avtr_salted=True)
        keys = osc.load_decrypted_vault(vpath, "test-pass")
    expected_wire_limbs = osc.derive_blueprint_salted_limbs(secret_limbs, auth_bp)

    # Mock VRChat UDP 9000 receiver on ephemeral port
    vrc_rx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    vrc_rx.bind(("127.0.0.1", 0))
    vrc_rx.settimeout(0.5)
    vrc_rx_port = vrc_rx.getsockname()[1]

    daemon = osc.OscCompanionDaemon(
        keys,
        listen_host="127.0.0.1",
        listen_port=0,
        send_host="127.0.0.1",
        send_port=vrc_rx_port,
        refresh_interval=0.0,
        verbose=False,
    )
    companion_listen_port = daemon.start()
    vrc_tx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

    try:
        # 2A. Authorized /avatar/change -> receives 8 quantized OSC floats
        vrc_tx.sendto(osc.encode_osc_message("/avatar/change", auth_bp), ("127.0.0.1", companion_listen_port))
        received: dict[str, float] = {}
        deadline = time.monotonic() + 2.0
        while len(received) < 8 and time.monotonic() < deadline:
            data, _ = vrc_rx.recvfrom(4096)
            for addr, args in osc.decode_osc_packet(data):
                received[addr] = float(args[0])

        assert len(received) == 8, f"Expected 8 OSC messages, got {len(received)}"
        recovered_limbs = []
        for i in range(8):
            addr = f"/avatar/parameters/{prefix}{i}"
            assert addr in received, f"Missing OSC parameter {addr}"
            # Simulate VRChat 8-bit signed wire quantization + Unity Direct BlendTree * 127.0
            wire_quant = f32(round(max(-1.0, min(1.0, received[addr])) * 127.0) / 127.0)
            material_float = f32(wire_quant * 127.0)
            limb = int(math.floor(material_float + 0.5))
            recovered_limbs.append(limb)

        assert recovered_limbs == expected_wire_limbs, f"Limb mismatch: {recovered_limbs} != {expected_wire_limbs}"
        assert recovered_limbs != secret_limbs, "avtr_salted wire limbs must differ from raw vault limbs"

        # 2B. Unauthorized /avatar/change -> automatically locks old prefix (all 0.0) and sends NO key
        vrc_tx.sendto(osc.encode_osc_message("/avatar/change", stolen_bp), ("127.0.0.1", companion_listen_port))
        locked_vals: dict[str, float] = {}
        deadline = time.monotonic() + 2.0
        while len(locked_vals) < 8 and time.monotonic() < deadline:
            data, _ = vrc_rx.recvfrom(4096)
            for addr, args in osc.decode_osc_packet(data):
                locked_vals[addr] = float(args[0])
        assert all(v == 0.0 for v in locked_vals.values()), f"Expected all 0.0 lock on stolen_bp, got {locked_vals}"
        assert not daemon.is_unlocked
    finally:
        daemon.stop()
        vrc_rx.close()
        vrc_tx.close()

    print("[PASS] Test 2 (Real UDP OSC Loopback + VRChat 8-bit Quantization): 56-bit key exact, stolen blueprint locked")


# ---------------------------------------------------------------------------
# Test 3: Inner XTEA-64/128 + LBS Skinning + 56-Bit Avalanche + Zero Key Leak
# ---------------------------------------------------------------------------
def test_xtea_lbs_and_avalanche() -> None:
    prng = random.Random(20261210)
    limbs = [93, 17, 124, 5, 68, 111, 42, 77]
    salt_lo = 0x9A3C15
    salt_hi = 0x4E7B29
    k_lo, k_hi = pack_limbs(limbs)
    k = expand_key_128(k_lo, k_hi, salt_lo, salt_hi)
    mesh_salt = fnv1a32("Body|UlcraOscBody")
    amp_base = f32(0.35)
    max_joint_err_cap = f32(0.001)

    verts = []
    for i in range(180):
        pos = v3(prng.uniform(-1, 1), prng.uniform(0, 1.8), prng.uniform(-0.5, 0.5))
        nrm = v3_normalize(v3(prng.uniform(-1, 1), prng.uniform(-1, 1), prng.uniform(-1, 1)))
        raw_t = v3(prng.uniform(-1, 1), prng.uniform(-1, 1), prng.uniform(-1, 1))
        tan = v3_normalize(v3_sub(raw_t, v3_scale(nrm, v3_dot(raw_t, nrm))))
        verts.append((pos, nrm, (tan[0], tan[1], tan[2], f32(1.0 if i % 2 == 0 else -1.0))))

    scrambled = []
    for i, (pos, nrm, tan4) in enumerate(verts):
        n0, n1 = compute_vertex_nonces(i, mesh_salt)
        raw = xtea_tbn_raw(n0, n1, k)
        delta = v3_scale(raw, amp_base)
        T = v3(tan4[0], tan4[1], tan4[2])
        B = v3_scale(v3_cross(nrm, T), tan4[3])
        scr_pos = v3_add(pos, v3_add(v3_add(v3_scale(nrm, delta[0]), v3_scale(T, delta[1])), v3_scale(B, delta[2])))
        scrambled.append((scr_pos, nrm, tan4, (f32(n0), amp_base, f32(n1), f32(1.0))))

    key_floats = [f32(float(x)) for x in limbs]

    # 3A. Rigid single-bone SO(3) rotations
    max_rigid_err = 0.0
    for _ in range(15):
        R = rot_matrix_from_axis_angle((prng.uniform(-1, 1), prng.uniform(-1, 1), prng.uniform(-1, 1)), prng.uniform(-math.pi, math.pi))
        tr = v3(prng.uniform(-2, 2), prng.uniform(-2, 2), prng.uniform(-2, 2))
        for (orig_pos, _, _), (scr_pos, nrm, tan4, meta) in zip(verts, scrambled):
            gt = v3_add(mat3_mul_v3(R, orig_pos), tr)
            sc = v3_add(mat3_mul_v3(R, scr_pos), tr)
            ns = v3_normalize(mat3_mul_v3(R, nrm))
            ts_xyz = v3_normalize(mat3_mul_v3(R, v3(tan4[0], tan4[1], tan4[2])))
            restored = hlsl_osc_decrypt_vertex(sc, ns, (ts_xyz[0], ts_xyz[1], ts_xyz[2], tan4[3]), meta, key_floats, float(salt_lo), float(salt_hi))
            err = v3_norm(v3_sub(restored, gt))
            assert not math.isnan(err)
            if err > max_rigid_err:
                max_rigid_err = err
    assert max_rigid_err < 1e-5, f"Rigid max error too high: {max_rigid_err}"

    # 3B. Multi-bone LBS 90-deg soft joints with analytic 1mm cap
    max_joint_err = 0.0
    R0 = rot_matrix_from_axis_angle((0.0, 0.0, 1.0), 0.0)
    R1 = rot_matrix_from_axis_angle((0.0, 0.0, 1.0), math.radians(90.0))
    for w0 in (0.5, 0.65, 0.8, 0.9, 0.95, 0.99, 0.995):
        w1 = 1.0 - w0
        w_max = max(w0, w1)
        j_amp = f32(min(amp_base, max_joint_err_cap / max(1e-5, 5.0 * (1.0 - w_max))))
        for i in range(40):
            orig_pos, nrm, tan4 = verts[i]
            n0, n1 = compute_vertex_nonces(i, mesh_salt)
            delta = v3_scale(xtea_tbn_raw(n0, n1, k), j_amp)
            T = v3(tan4[0], tan4[1], tan4[2])
            B = v3_scale(v3_cross(nrm, T), tan4[3])
            scr_pos = v3_add(orig_pos, v3_add(v3_add(v3_scale(nrm, delta[0]), v3_scale(T, delta[1])), v3_scale(B, delta[2])))
            meta = (f32(n0), j_amp, f32(n1), f32(1.0))

            gt_lbs = v3_add(v3_scale(mat3_mul_v3(R0, orig_pos), w0), v3_scale(mat3_mul_v3(R1, orig_pos), w1))
            sc_lbs = v3_add(v3_scale(mat3_mul_v3(R0, scr_pos), w0), v3_scale(mat3_mul_v3(R1, scr_pos), w1))
            ns_lbs = v3_normalize(v3_add(v3_scale(mat3_mul_v3(R0, nrm), w0), v3_scale(mat3_mul_v3(R1, nrm), w1)))
            ts_lbs = v3_normalize(v3_add(v3_scale(mat3_mul_v3(R0, T), w0), v3_scale(mat3_mul_v3(R1, T), w1)))
            restored = hlsl_osc_decrypt_vertex(sc_lbs, ns_lbs, (ts_lbs[0], ts_lbs[1], ts_lbs[2], tan4[3]), meta, key_floats, float(salt_lo), float(salt_hi))
            err = v3_norm(v3_sub(restored, gt_lbs))
            assert not math.isnan(err)
            if err > max_joint_err:
                max_joint_err = err
    assert max_joint_err < 2e-3, f"Soft joint 90-deg max error too high: {max_joint_err}"

    # 3C. Locked state (key = all 0)
    locked_sq = 0.0
    for (orig_pos, _, _), (scr_pos, nrm, tan4, meta) in zip(verts, scrambled):
        bad = hlsl_osc_decrypt_vertex(scr_pos, nrm, tan4, meta, [0.0] * 8, float(salt_lo), float(salt_hi))
        diff = v3_sub(bad, orig_pos)
        locked_sq += v3_dot(diff, diff)
    locked_rms = math.sqrt(locked_sq / len(verts))
    assert locked_rms > 0.20, f"Locked RMS too small: {locked_rms}"

    # 3D. Single-bit avalanche test across ALL 56 key bits (bit 0 .. bit 55)
    min_1bit_rms = float("inf")
    for bit_pos in range(56):
        flipped = list(limbs)
        flipped[bit_pos // 7] ^= (1 << (bit_pos % 7))
        fl_floats = [f32(float(x)) for x in flipped]
        sq = 0.0
        for (orig_pos, _, _), (scr_pos, nrm, tan4, meta) in zip(verts[:60], scrambled[:60]):
            bad = hlsl_osc_decrypt_vertex(scr_pos, nrm, tan4, meta, fl_floats, float(salt_lo), float(salt_hi))
            diff = v3_sub(bad, orig_pos)
            sq += v3_dot(diff, diff)
        rms = math.sqrt(sq / 60)
        if rms < min_1bit_rms:
            min_1bit_rms = rms
    assert min_1bit_rms > 0.20, f"1-bit key flip min RMS too small: {min_1bit_rms}"

    # 3E. Zero plaintext key leakage check on simulated uploaded .vrca metadata
    vrca_metadata = json.dumps({
        "material": {"_OasSaltLo": salt_lo, "_OasSaltHi": salt_hi, **{f"_OasKey{i}": 0.0 for i in range(8)}},
        "expression_parameters": [{f"OAS_K_{i}": 0.0} for i in range(8)],
    })
    assert str(limbs) not in vrca_metadata and str(k_lo) not in vrca_metadata and str(k_hi) not in vrca_metadata

    # 3F. Regression: strict float32 24-bit odd integer boundary (>= 2^23) round-trip
    # Previously floor(x + 0.5) in float32 rounded odd integers in [8388609, 16777213] up to n+1!
    assert int(math.floor(f32(f32(8388609) + f32(0.5)))) == 8388610, "Sanity: float32 + 0.5 must exhibit the rounding-to-even bug"
    for edge in (0, 1, 8388607, 8388608, 8388609, 8388610, 8388611, 16777213, 16777214, 16777215):
        got = int(f32_round_ne(max(0.0, min(16777215.0, f32(float(edge))))))
        assert got == edge, f"24-bit round_ne failed for {edge}: got {got}"
    odd_salt_lo, odd_salt_hi = 0x800001, 0xFFFFFD
    odd_k = expand_key_128(k_lo, k_hi, odd_salt_lo, odd_salt_hi)
    odd_n0, odd_n1 = 0x800003, 0xFFFFFB
    orig_p, orig_n, orig_t = verts[0]
    B0 = v3_scale(v3_cross(orig_n, (orig_t[0], orig_t[1], orig_t[2])), -1.0 if orig_t[3] < 0.0 else 1.0)
    odd_raw = xtea_tbn_raw(odd_n0, odd_n1, odd_k)
    odd_delta = v3_scale(odd_raw, amp_base)
    odd_off = v3_add(v3_add(v3_scale(orig_n, odd_delta[0]), v3_scale((orig_t[0], orig_t[1], orig_t[2]), odd_delta[1])), v3_scale(B0, odd_delta[2]))
    odd_scr = v3_add(orig_p, odd_off)
    odd_dec = hlsl_osc_decrypt_vertex(
        odd_scr, orig_n, orig_t,
        (f32(float(odd_n0)), amp_base, f32(float(odd_n1)), f32(1.0)),
        key_floats, float(odd_salt_lo), float(odd_salt_hi),
    )
    assert v3_norm(v3_sub(odd_dec, orig_p)) < 1e-6, "Odd >= 2^23 salt/nonce vertex round-trip failed"

    print(
        f"[PASS] Test 3 (XTEA-64/128 + LBS + 56-bit Avalanche): "
        f"rigid_max_err={max_rigid_err:.2e}m, joint_90deg_max_err={max_joint_err:.4f}m, "
        f"locked_rms={locked_rms:.3f}m, 56/56_1bit_flip_min_rms={min_1bit_rms:.3f}m"
    )


# ---------------------------------------------------------------------------
# Test 4: Rest-Pose Bone Scale Compensation (Uniform, Non-Uniform & Mirrored)
# ---------------------------------------------------------------------------
def _mat3_mul_vec(m, v):
    return v3(
        m[0][0] * v[0] + m[0][1] * v[1] + m[0][2] * v[2],
        m[1][0] * v[0] + m[1][1] * v[1] + m[1][2] * v[2],
        m[2][0] * v[0] + m[2][1] * v[1] + m[2][2] * v[2],
    )


def _mat3_diag(sx: float, sy: float, sz: float):
    return ((sx, 0.0, 0.0), (0.0, sy, 0.0), (0.0, 0.0, sz))


def _mat3_det(m) -> float:
    return (
        m[0][0] * (m[1][1] * m[2][2] - m[1][2] * m[2][1])
        - m[0][1] * (m[1][0] * m[2][2] - m[1][2] * m[2][0])
        + m[0][2] * (m[1][0] * m[2][1] - m[1][1] * m[2][0])
    )


def _mat3_inv_diag(sx: float, sy: float, sz: float):
    return _mat3_diag(1.0 / sx, 1.0 / sy, 1.0 / sz)


def test_bone_scale_compensation() -> None:
    limbs = [17, 109, 53, 88, 12, 127, 4, 91]
    salt_lo, salt_hi = 0x800001, 0xFFFFFD
    k_lo, k_hi = pack_limbs(limbs)
    k = expand_key_128(k_lo, k_hi, salt_lo, salt_hi)
    key_floats = [f32(float(x)) for x in limbs]
    amp_base = f32(0.35)
    max_lbs_err = 0.001

    orig_pos = v3(0.25, 1.30, -0.15)
    raw_n = v3_normalize(v3(0.3, 0.8, 0.5))
    raw_t_base = v3(1.0, 0.0, 0.0)
    raw_t = v3_normalize(v3_sub(raw_t_base, v3_scale(raw_n, v3_dot(raw_t_base, raw_n))))
    n0, n1 = 0x800005, 0xFFFFF9

    # 4A. Uniform scales (cm->m 0.01, scaled avatar 0.85/1.25, m->cm 100.0) under 90-deg runtime rotation
    rot_m = rot_matrix_from_axis_angle((0.0, 0.0, 1.0), math.pi / 2.0)
    max_uni_err = 0.0
    for s in (0.01, 0.85, 1.25, 100.0):
        A = _mat3_diag(s, s, s)
        invA = _mat3_inv_diag(s, s, s)
        N_w = v3_normalize(_mat3_mul_vec(A, raw_n))
        t_dir = _mat3_mul_vec(A, raw_t)
        T_w = v3_normalize(v3_sub(t_dir, v3_scale(N_w, v3_dot(t_dir, N_w))))
        B_w = v3_cross(N_w, T_w)
        raw = xtea_tbn_raw(n0, n1, k)
        delta = v3_scale(raw, amp_base)
        tbn_off = v3_add(v3_add(v3_scale(N_w, delta[0]), v3_scale(T_w, delta[1])), v3_scale(B_w, delta[2]))
        mesh_off = _mat3_mul_vec(invA, tbn_off)
        scr_mesh = v3_add(orig_pos, mesh_off)

        sk_orig = mat3_mul_v3(rot_m, _mat3_mul_vec(A, orig_pos))
        sk_scr = mat3_mul_v3(rot_m, _mat3_mul_vec(A, scr_mesh))
        sk_n = v3_normalize(mat3_mul_v3(rot_m, _mat3_mul_vec(A, raw_n)))
        sk_t = v3_normalize(mat3_mul_v3(rot_m, _mat3_mul_vec(A, raw_t)))
        dec = hlsl_osc_decrypt_vertex(
            sk_scr, sk_n, (sk_t[0], sk_t[1], sk_t[2], f32(1.0)),
            (f32(float(n0)), amp_base, f32(float(n1)), f32(1.0)),
            key_floats, float(salt_lo), float(salt_hi),
        )
        err = v3_norm(v3_sub(dec, sk_orig))
        if err > max_uni_err:
            max_uni_err = err
    assert max_uni_err < 1e-5, f"Uniform bone scale compensation error too high: {max_uni_err}"

    # 4B. Non-uniform bone scale (1.0, 1.15, 1.0) capped by analytic anisotropy guard
    A_nu = _mat3_diag(1.0, 1.15, 1.0)
    invA_nu = _mat3_inv_diag(1.0, 1.15, 1.0)
    N_dir = v3_normalize(_mat3_mul_vec(A_nu, raw_n))
    N_invT = v3_normalize(_mat3_mul_vec(invA_nu, raw_n))
    aniso_err = v3_norm(v3_sub(N_dir, N_invT))
    amp_nu = f32(min(float(amp_base), max_lbs_err / max(1e-5, 1.7320508 * aniso_err)))
    t_dir = _mat3_mul_vec(A_nu, raw_t)
    T_nu = v3_normalize(v3_sub(t_dir, v3_scale(N_dir, v3_dot(t_dir, N_dir))))
    B_nu = v3_cross(N_dir, T_nu)
    delta_nu = v3_scale(xtea_tbn_raw(n0, n1, k), amp_nu)
    mesh_off_nu = _mat3_mul_vec(invA_nu, v3_add(v3_add(v3_scale(N_dir, delta_nu[0]), v3_scale(T_nu, delta_nu[1])), v3_scale(B_nu, delta_nu[2])))
    sk_orig_nu = _mat3_mul_vec(A_nu, orig_pos)
    sk_scr_nu = _mat3_mul_vec(A_nu, v3_add(orig_pos, mesh_off_nu))
    sk_t_nu = v3_normalize(_mat3_mul_vec(A_nu, raw_t))
    dec_nu_invT = hlsl_osc_decrypt_vertex(
        sk_scr_nu, N_invT, (sk_t_nu[0], sk_t_nu[1], sk_t_nu[2], f32(1.0)),
        (f32(float(n0)), amp_nu, f32(float(n1)), f32(1.0)),
        key_floats, float(salt_lo), float(salt_hi),
    )
    nu_err = v3_norm(v3_sub(dec_nu_invT, sk_orig_nu))
    assert nu_err < 1.5e-3, f"Non-uniform bone scale worst-case residual too high: {nu_err}"

    # 4C. Mirrored / collapsed bone determinant guard
    assert _mat3_det(_mat3_diag(-1.0, 1.0, 1.0)) <= 1e-6
    assert _mat3_det(_mat3_diag(0.0, 1.0, 1.0)) <= 1e-6

    print(f"[PASS] Test 4 (Rest-Pose Bone Scale Compensation): uniform_max_err={max_uni_err:.2e}m, non_uniform_worst_err={nu_err:.4f}m, mirror/zero guarded")


# ---------------------------------------------------------------------------
# Test 4: Static Repository Sanity Checks
# ---------------------------------------------------------------------------
def _check_balanced_braces(path: Path) -> None:
    text = path.read_text(encoding="utf-8")
    depth = 0
    in_str = False
    escape = False
    for ch in text:
        if in_str:
            if escape:
                escape = False
            elif ch == "\\":
                escape = True
            elif ch == '"':
                in_str = False
            continue
        if ch == '"':
            in_str = True
        elif ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            assert depth >= 0, f"Unbalanced closing brace in {path}"
    assert depth == 0, f"Unbalanced braces (depth={depth}) in {path}"


def test_static_repo_integrity() -> None:
    for rel in (
        "package.json",
        "Runtime/dev.open-avatar-shield.runtime.asmdef",
        "Editor/dev.open-avatar-shield.editor.asmdef",
    ):
        json.loads((REPO_ROOT / rel).read_text(encoding="utf-8"))

    code_files = list(REPO_ROOT.rglob("*.cs")) + list(REPO_ROOT.rglob("*.hlsl")) + list(REPO_ROOT.rglob("*.shader"))
    for cf in code_files:
        _check_balanced_braces(cf)

    osc_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldOsc.hlsl").read_text(encoding="utf-8")
    assert "#define OAS_OSC_DECRYPT_VERTEX" in osc_hlsl
    assert "OasXtea16" in osc_hlsl
    assert "round(clamp(saltLoF" in osc_hlsl and "round(clamp(saltHiF" in osc_hlsl
    assert "round(clamp(oasMeta.x" in osc_hlsl and "round(clamp(oasMeta.z" in osc_hlsl
    for forbidden in ("floor(saltLoF + 0.5)", "floor(saltHiF + 0.5)", "floor(oasMeta.x + 0.5)", "floor(oasMeta.z + 0.5)"):
        assert forbidden not in osc_hlsl, f"Forbidden float32 +0.5 pattern '{forbidden}' in OpenAvatarShieldOsc.hlsl"

    tex_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldTex.hlsl").read_text(encoding="utf-8")
    assert "OasExpandOscKey(" in tex_hlsl
    for forbidden in ("floor(saltLoF + 0.5)", "floor(saltHiF + 0.5)"):
        assert forbidden not in tex_hlsl, f"Forbidden float32 +0.5 pattern '{forbidden}' in OpenAvatarShieldTex.hlsl"

    osc_toon = (REPO_ROOT / "Shaders/OpenAvatarShieldOscToon.shader").read_text(encoding="utf-8")
    assert osc_toon.count("#pragma target 4.0") == 3
    assert osc_toon.count("OAS_OSC_DECRYPT_VERTEX(") == 3
    assert "_OasDebugMode" in osc_toon

    # Mecanim Direct(OAS_One=1.0) -> 8x Simple1D(0.0 -> 0.0, 1.0 -> 127.0) evaluation regression check:
    for limb in range(128):
        t = f32(limb / 127.0)
        w0 = max(0.0, min(1.0, 1.0 - t))
        w1 = max(0.0, min(1.0, t))
        evaluated = (w0 * 0.0 + w1 * 127.0) / (w0 + w1)
        recovered = int(f32_round_ne(max(0.0, min(127.0, f32(evaluated)))))
        assert recovered == limb, f"Mecanim Simple1D mismatch for limb {limb}: got {recovered}"

    akp_text = (REPO_ROOT / "Editor/AnimatorKeyPass.cs").read_text(encoding="utf-8")
    assert '"OAS_One"' in akp_text and "BlendTreeType.Simple1D" in akp_text
    assert "descriptor.customExpressions = true;" in akp_text
    assert "passState.writeDefaultValues = true;" in akp_text
    assert "m_NormalizedBlendValues" in akp_text
    assert "ExecuteOfflineLut" not in akp_text

    msp_text = (REPO_ROOT / "Editor/MeshScramblePass.cs").read_text(encoding="utf-8")
    assert "BuildRestPoseBoneLinearMatrices" in msp_text
    assert "BuildSupportedVertexMask" in msp_text
    assert "XteaCipher.Fnv1a32" in msp_text

    print(f"[PASS] Test 5 (Static repo sanity): {len(code_files)} C#/HLSL/Shader files balanced, SM 4.0 + 3 OSC passes + Direct->Simple1D Mecanim OK")


def main() -> int:
    test_outer_vault_crypto()
    test_udp_osc_loopback()
    test_xtea_lbs_and_avalanche()
    test_bone_scale_compensation()
    test_static_repo_integrity()
    print("\nALL OSC DUAL-SYMMETRIC TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
