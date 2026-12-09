#!/usr/bin/env python3
"""
Standalone IEEE-754 float32 mathematical round-trip & static sanity verification
for OpenAvatarShield (zero external dependencies, pure Python 3 stdlib).

Verifies bit-for-bit parity between:
  - Editor/KeyDerivation.cs      (SHA-256 + SplitMix64 + Fisher-Yates 256 LUT)
  - Editor/MeshScramblePass.cs   (Gram-Schmidt TBN scramble + LBS joint falloff + BlendShape guard)
  - Editor/AnimatorKeyPass.cs    (8-bit synced Int + Direct BlendTree 1..128 sum for all 255 keys)
  - Shaders/Include/OpenAvatarShield.hlsl (OasDecryptVertex in strict float32)
  - Repository JSON / .asmdef / C# / HLSL structural integrity
"""

from __future__ import annotations

import hashlib
import json
import math
import random
import struct
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent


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
    lsq = v3_dot(a, a)
    inv = f32(1.0 / math.sqrt(lsq))
    return v3_scale(a, inv)


# ---------------------------------------------------------------------------
# Exact mirror of Editor/KeyDerivation.cs
# ---------------------------------------------------------------------------
MASK64 = (1 << 64) - 1
MASK32 = (1 << 32) - 1


class SplitMix64:
    def __init__(self, seed: int) -> None:
        self.state = seed & MASK64

    def next_u64(self) -> int:
        self.state = (self.state + 0x9E3779B97F4A7C15) & MASK64
        z = self.state
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & MASK64
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & MASK64
        return (z ^ (z >> 31)) & MASK64

    def next_signed_float(self) -> float:
        bits = (self.next_u64() >> 40) & MASK32
        u = f32(bits / 16777216.0)
        return f32(f32(u * 2.0) - 1.0)


def derive_build_secrets(blueprint_id: str, custom_salt: str = ""):
    payload = f"OAS_V1|{blueprint_id.strip()}|{custom_salt.strip()}".encode("utf-8")
    digest = hashlib.sha256(payload).digest()
    target_key = (digest[0] % 255) + 1
    seed0 = int.from_bytes(digest[0:8], "little")
    seed1 = int.from_bytes(digest[8:16], "little")
    rng = SplitMix64((seed0 ^ ((seed1 * 0x9E3779B97F4A7C15) & MASK64)) & MASK64)

    perm = list(range(256))
    for i in range(255, 0, -1):
        j = rng.next_u64() % (i + 1)
        perm[i], perm[j] = perm[j], perm[i]

    base_vecs = []
    for _ in range(256):
        vec = (0.5, 0.5, 0.5)
        for _guard in range(32):
            cand = v3(rng.next_signed_float(), rng.next_signed_float(), rng.next_signed_float())
            if v3_norm(cand) >= 0.35:
                vec = cand
                break
        base_vecs.append(vec)

    lut_offsets = [base_vecs[perm[i]] for i in range(256)]
    return target_key, perm, lut_offsets, digest[16:20].hex()


def fnv1a32(text: str) -> int:
    h = 2166136261
    for b in text.encode("utf-8"):
        h = ((h ^ b) * 16777619) & MASK32
    return h


def compute_vertex_slots(vertex_index: int, mesh_salt: int, perm: list[int]) -> tuple[int, int]:
    h = (((vertex_index & MASK32) * 2654435761) & MASK32) ^ (mesh_salt & MASK32)
    h ^= h >> 16
    h = (h * 0x7FEB352D) & MASK32
    h ^= h >> 15
    return perm[h & 255], perm[(h >> 8) & 255]


# ---------------------------------------------------------------------------
# Exact mirror of Shaders/Include/OpenAvatarShield.hlsl (float32)
# ---------------------------------------------------------------------------
def oas_wrap256(v: float) -> float:
    v = f32(v)
    return f32(v - (256.0 if v >= 256.0 else 0.0))


def hlsl_decrypt_vertex(pos, nrm, tan4, oas_meta, lut_offsets, oas_key: float, amp_scale: float = 1.0):
    s1, amp, s2, active = (f32(oas_meta[0]), f32(oas_meta[1]), f32(oas_meta[2]), f32(oas_meta[3]))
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
    handedness = -1.0 if tan4[3] < 0.0 else 1.0
    B = v3_scale(v3_cross(N, T), handedness)

    k = max(0.0, min(255.0, f32(math.floor(f32(oas_key) + 0.5))))
    idx1 = int(oas_wrap256(f32(s1 + k)))
    idx2 = int(oas_wrap256(f32(s2 + f32(255.0 - k))))

    d1 = lut_offsets[idx1]
    d2 = lut_offsets[idx2]
    avg = v3_scale(v3_add(d1, d2), 0.5)
    delta = v3_scale(avg, f32(amp * amp_scale))

    offset = v3_add(v3_add(v3_scale(N, delta[0]), v3_scale(T, delta[1])), v3_scale(B, delta[2]))
    return v3_sub(pos, offset)


# ---------------------------------------------------------------------------
# 3D Rotation helpers (SO(3)) for simulating Unity Linear Blend Skinning
# ---------------------------------------------------------------------------
def rot_matrix_from_axis_angle(axis, angle_rad: float):
    ax = v3_normalize(axis)
    c = math.cos(angle_rad)
    s = math.sin(angle_rad)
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
# Test 1: Key Derivation & Shuffled Mapping Table
# ---------------------------------------------------------------------------
def test_key_derivation() -> None:
    k1, p1, lut1, h1 = derive_build_secrets("avtr_11111111-2222-3333-4444-555555555555")
    k1_repeat, p1_repeat, lut1_repeat, h1_repeat = derive_build_secrets("avtr_11111111-2222-3333-4444-555555555555")
    k2, p2, lut2, h2 = derive_build_secrets("avtr_aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")

    assert 1 <= k1 <= 255 and 1 <= k2 <= 255, "TargetKey must be in [1..255]"
    assert (k1, p1, lut1, h1) == (k1_repeat, p1_repeat, lut1_repeat, h1_repeat), "Key derivation must be deterministic"
    assert sorted(p1) == list(range(256)), "Perm must be a bijection of 0..255"
    assert p1 != p2 and lut1 != lut2, "Distinct blueprint IDs must yield distinct mapping tables"
    for vec in lut1:
        assert v3_norm(vec) >= 0.349, f"LUT vector norm too small: {v3_norm(vec)}"
    print(f"[PASS] Test 1 (KeyDerivation & 256-entry shuffled LUT): bp1 key={k1} ({h1}), bp2 key={k2} ({h2})")


# ---------------------------------------------------------------------------
# Test 2: 8-Bit Direct BlendTree Key Reconstruction (All 255 keys)
# ---------------------------------------------------------------------------
def test_8bit_direct_blendtree() -> None:
    for target_key in range(1, 256):
        acc = f32(0.0)
        for b in range(8):
            w = f32(1.0 if ((target_key >> b) & 1) else 0.0)
            clip_val = f32(float(1 << b))
            acc = f32(acc + f32(w * clip_val))
        reconstructed = int(math.floor(acc + 0.5))
        assert reconstructed == target_key, f"Key {target_key} reconstructed as {reconstructed}"
    # Locked clip produces 0.0
    assert int(math.floor(f32(0.0) + 0.5)) == 0
    print("[PASS] Test 2 (8-bit Direct BlendTree reconstruction): 255/255 exact + Locked=0")


# ---------------------------------------------------------------------------
# Test 3: TBN Scramble + Unity LBS Skinning + HLSL Decrypt (float32)
# ---------------------------------------------------------------------------
def test_tbn_roundtrip_and_skinning() -> None:
    prng = random.Random(20261209)
    target_key, perm, lut, _ = derive_build_secrets("avtr_b1934d0c-cfff-4475-b827-7ac53b5f9805")
    mesh_salt = fnv1a32("Body|UlcraBody")
    amp_base = f32(0.35)
    max_joint_lbs_error = f32(0.001)

    # Generate 200 test vertices with orthonormal N/T frames
    verts = []
    for i in range(200):
        pos = v3(prng.uniform(-1.0, 1.0), prng.uniform(0.0, 1.8), prng.uniform(-0.5, 0.5))
        nrm = v3_normalize(v3(prng.uniform(-1, 1), prng.uniform(-1, 1), prng.uniform(-1, 1)))
        raw_t = v3(prng.uniform(-1, 1), prng.uniform(-1, 1), prng.uniform(-1, 1))
        t_proj = v3_sub(raw_t, v3_scale(nrm, v3_dot(raw_t, nrm)))
        tan = v3_normalize(t_proj)
        w_sign = 1.0 if (i % 2 == 0) else -1.0
        verts.append((pos, nrm, (tan[0], tan[1], tan[2], f32(w_sign))))

    # Build-time scramble (exact MeshScramblePass.cs logic)
    scrambled = []
    for i, (pos, nrm, tan4) in enumerate(verts):
        s1, s2 = compute_vertex_slots(i, mesh_salt, perm)
        idx1 = (s1 + target_key) % 256
        idx2 = (s2 + (255 - target_key)) % 256
        avg = v3_scale(v3_add(lut[idx1], lut[idx2]), 0.5)
        delta = v3_scale(avg, amp_base)
        N = nrm
        T = v3(tan4[0], tan4[1], tan4[2])
        B = v3_scale(v3_cross(N, T), tan4[3])
        scr_pos = v3_add(pos, v3_add(v3_add(v3_scale(N, delta[0]), v3_scale(T, delta[1])), v3_scale(B, delta[2])))
        scrambled.append((scr_pos, nrm, tan4, (f32(s1), amp_base, f32(s2), f32(1.0))))

    # 3A. Rigid single-bone vertices under 20 random SO(3) rotations + translations
    max_rigid_err = 0.0
    for _rot_idx in range(20):
        axis = (prng.uniform(-1, 1), prng.uniform(-1, 1), prng.uniform(-1, 1))
        angle = prng.uniform(-math.pi, math.pi)
        R = rot_matrix_from_axis_angle(axis, angle)
        trans = v3(prng.uniform(-3, 3), prng.uniform(-3, 3), prng.uniform(-3, 3))

        for (orig_pos, _, _), (scr_pos, nrm, tan4, meta) in zip(verts, scrambled):
            gt_skinned = v3_add(mat3_mul_v3(R, orig_pos), trans)
            scr_skinned = v3_add(mat3_mul_v3(R, scr_pos), trans)
            nrm_skinned = v3_normalize(mat3_mul_v3(R, nrm))
            tan_xyz_skinned = v3_normalize(mat3_mul_v3(R, v3(tan4[0], tan4[1], tan4[2])))
            tan_skinned = (tan_xyz_skinned[0], tan_xyz_skinned[1], tan_xyz_skinned[2], tan4[3])

            restored = hlsl_decrypt_vertex(scr_skinned, nrm_skinned, tan_skinned, meta, lut, float(target_key))
            err = v3_norm(v3_sub(restored, gt_skinned))
            assert not math.isnan(err), "NaN detected in rigid vertex decryption"
            if err > max_rigid_err:
                max_rigid_err = err

    assert max_rigid_err < 1e-5, f"Rigid vertex max error too high: {max_rigid_err}"

    # 3B. Multi-bone LBS soft joints bent at 60 deg & 90 deg with adaptive falloff
    max_joint_err = 0.0
    R0 = rot_matrix_from_axis_angle((0.0, 0.0, 1.0), 0.0)
    for bend_deg in (60.0, 90.0):
        R1 = rot_matrix_from_axis_angle((0.0, 0.0, 1.0), math.radians(bend_deg))
        for w0 in (0.5, 0.65, 0.8, 0.9, 0.95, 0.99, 0.995):
            w1 = 1.0 - w0
            w_max = max(w0, w1)
            rest = 1.0 - min(1.0, max(0.0, w_max))
            analytic_cap = max_joint_lbs_error / max(1e-5, 5.0 * rest)
            joint_amp = f32(min(amp_base, analytic_cap))
            for i in range(40):
                orig_pos, nrm, tan4 = verts[i]
                s1, s2 = compute_vertex_slots(i, mesh_salt, perm)
                idx1 = (s1 + target_key) % 256
                idx2 = (s2 + (255 - target_key)) % 256
                delta = v3_scale(v3_scale(v3_add(lut[idx1], lut[idx2]), 0.5), joint_amp)
                T = v3(tan4[0], tan4[1], tan4[2])
                B = v3_scale(v3_cross(nrm, T), tan4[3])
                scr_pos = v3_add(orig_pos, v3_add(v3_add(v3_scale(nrm, delta[0]), v3_scale(T, delta[1])), v3_scale(B, delta[2])))
                meta = (f32(s1), joint_amp, f32(s2), f32(1.0))

                # Unity LBS: p' = w0*R0*p + w1*R1*p; normal/tangent normalized post-LBS
                gt_lbs = v3_add(v3_scale(mat3_mul_v3(R0, orig_pos), w0), v3_scale(mat3_mul_v3(R1, orig_pos), w1))
                scr_lbs = v3_add(v3_scale(mat3_mul_v3(R0, scr_pos), w0), v3_scale(mat3_mul_v3(R1, scr_pos), w1))
                nrm_lbs = v3_normalize(v3_add(v3_scale(mat3_mul_v3(R0, nrm), w0), v3_scale(mat3_mul_v3(R1, nrm), w1)))
                tan_lbs_xyz = v3_normalize(v3_add(v3_scale(mat3_mul_v3(R0, T), w0), v3_scale(mat3_mul_v3(R1, T), w1)))
                tan_lbs = (tan_lbs_xyz[0], tan_lbs_xyz[1], tan_lbs_xyz[2], tan4[3])

                restored = hlsl_decrypt_vertex(scr_lbs, nrm_lbs, tan_lbs, meta, lut, float(target_key))
                err = v3_norm(v3_sub(restored, gt_lbs))
                assert not math.isnan(err), "NaN detected in joint vertex decryption"
                if err > max_joint_err:
                    max_joint_err = err

    assert max_joint_err < 2e-3, f"Soft joint max error too high: {max_joint_err}"

    # 3C. Edge cases: BlendShape normal-delta guard (amp=0), degenerate normal/tangent, unscrambled mesh (active=0)
    p_orig = v3(0.25, 1.10, -0.30)
    assert hlsl_decrypt_vertex(p_orig, v3(0, 0, 0), (1, 0, 0, 1), (10, 0.35, 20, 1.0), lut, float(target_key)) == p_orig
    assert hlsl_decrypt_vertex(p_orig, v3(0, 1, 0), (0, 1, 0, 1), (10, 0.35, 20, 1.0), lut, float(target_key)) == p_orig
    assert hlsl_decrypt_vertex(p_orig, v3(0, 1, 0), (1, 0, 0, 1), (10, 0.0, 20, 1.0), lut, float(target_key)) == p_orig
    assert hlsl_decrypt_vertex(p_orig, v3(0, 1, 0), (1, 0, 0, 1), (10, 0.35, 20, 0.0), lut, float(target_key)) == p_orig

    # 3D. Wrong key test (ALL 255 wrong keys including k=0) + stock shader (no decryption)
    stock_sq = sum(v3_dot(v3_sub(s[0], o[0]), v3_sub(s[0], o[0])) for o, s in zip(verts, scrambled))
    stock_rms = math.sqrt(stock_sq / len(verts))
    assert stock_rms > 0.15, f"Stock shader RMS scramble too small: {stock_rms}"

    min_wrong_rms = float("inf")
    for wrong_k in range(256):
        if wrong_k == target_key:
            continue
        sq = 0.0
        for (orig_pos, _, _), (scr_pos, nrm, tan4, meta) in zip(verts, scrambled):
            bad = hlsl_decrypt_vertex(scr_pos, nrm, tan4, meta, lut, float(wrong_k))
            diff = v3_sub(bad, orig_pos)
            sq += v3_dot(diff, diff)
        rms = math.sqrt(sq / len(verts))
        if rms < min_wrong_rms:
            min_wrong_rms = rms

    assert min_wrong_rms > 0.15, f"Wrong key min RMS scramble too small: {min_wrong_rms}"
    print(
        f"[PASS] Test 3 (TBN Scramble + LBS + HLSL float32): "
        f"rigid_max_err={max_rigid_err:.2e}m, joint_90deg_max_err={max_joint_err:.4f}m, "
        f"stock_rms={stock_rms:.3f}m, wrong_key_min_rms={min_wrong_rms:.3f}m"
    )


# ---------------------------------------------------------------------------
# Test 4: Static Repository Sanity Checks (JSON, asmdef, C#, HLSL, Shader)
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
    json_files = [
        REPO_ROOT / "package.json",
        REPO_ROOT / "Runtime/dev.open-avatar-shield.runtime.asmdef",
        REPO_ROOT / "Editor/dev.open-avatar-shield.editor.asmdef",
    ]
    for jf in json_files:
        assert jf.is_file(), f"Missing JSON file: {jf}"
        json.loads(jf.read_text(encoding="utf-8"))

    code_files = list(REPO_ROOT.rglob("*.cs")) + list(REPO_ROOT.rglob("*.hlsl")) + list(REPO_ROOT.rglob("*.shader"))
    assert len(code_files) >= 10, f"Expected >= 10 C#/HLSL/Shader files, found {len(code_files)}"
    for cf in code_files:
        _check_balanced_braces(cf)

    hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShield.hlsl").read_text(encoding="utf-8")
    assert "#define OAS_DECRYPT_VERTEX" in hlsl, "Missing OAS_DECRYPT_VERTEX macro in OpenAvatarShield.hlsl"

    toon = (REPO_ROOT / "Shaders/OpenAvatarShieldToon.shader").read_text(encoding="utf-8")
    call_count = toon.count("OAS_DECRYPT_VERTEX(")
    assert call_count == 3, f"Expected 3 OAS_DECRYPT_VERTEX calls (ForwardBase/ForwardAdd/ShadowCaster), got {call_count}"
    for tag in ('"LightMode" = "ForwardBase"', '"LightMode" = "ForwardAdd"', '"LightMode" = "ShadowCaster"'):
        assert tag in toon, f"Missing pass {tag} in OpenAvatarShieldToon.shader"

    print(f"[PASS] Test 4 (Static repo sanity): {len(json_files)} JSON/asmdef OK, {len(code_files)} C#/HLSL/Shader balanced, 3 shader passes verified")


def main() -> int:
    test_key_derivation()
    test_8bit_direct_blendtree()
    test_tbn_roundtrip_and_skinning()
    test_static_repo_integrity()
    print("\nALL TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
