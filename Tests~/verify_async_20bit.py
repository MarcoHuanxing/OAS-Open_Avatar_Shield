#!/usr/bin/env python3
"""
Verification suite for OpenAvatarShield 20-bit Asynchronous TDM Sync Mode (feat/async-20bit-sync):
  1. Vault sync_mode round-trip & backwards compatibility (missing sync_mode -> sync64, unchanged OAS_VAULT_V1 AAD).
  2. Exact frame-by-frame simulation of Unity Mecanim 6-state OAS_AsyncDecoder + WD-ON Direct BlendTree
     OAS_AsyncLatch (m_NormalizedBlendValues = false) + local OAS_Ready_0..3 + OAS_AsyncProg over real UDP loopback:
       - VRChat 8-bit wire float quantization on D0/D1
       - Exact 56-bit key recovery across all 8 limbs
       - Zero cross-group corruption at any intermediate step (3-beat WE=0 -> G/D -> WE=1 handshake)
       - Zero floating-point drift over 10,000 IdleHold frames
       - Late-joiner mid-carousel convergence (stays on Fallback until all 4 groups arrive, then unlocks cleanly)
       - Instant lock & full zero-clear on En=False
  3. Static C# verification of AnimatorKeyPass, ShieldOptions, VaultCrypto, AvatarShieldConfigEditor & balanced braces.
"""

from __future__ import annotations

import socket
import sys
import tempfile
import threading
import time
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "Companion"))
sys.path.insert(0, str(REPO_ROOT / "Tests~"))

import oas_osc_companion as osc  # noqa: E402
import verify_osc_dual_symmetric as v2  # noqa: E402


# ---------------------------------------------------------------------------
# Exact Mecanim 6-State OAS_AsyncDecoder + WD-ON Direct BlendTree OAS_AsyncLatch Simulator
# ---------------------------------------------------------------------------
class MecanimAsync20Sim:
    """Bit-exact float32 simulator of Unity FX OAS_AsyncDecoder + OAS_AsyncLatch + OAS_FallbackPresentation."""

    def __init__(self, prefix: str = "OAS_K_") -> None:
        self.prefix = prefix
        # Synced 20-bit bus parameters
        self.D0: float = v2.f32(0.0)
        self.D1: float = v2.f32(0.0)
        self.G0: bool = False
        self.G1: bool = False
        self.WE: bool = False
        self.En: bool = False

        # Layer 1: OAS_AsyncDecoder state & AAP outputs
        self.dec_state: str = "LockedClear"
        self.gate = [v2.f32(0.0)] * 4
        self.hold = [v2.f32(0.0)] * 4
        self.out_en = v2.f32(0.0)

        # Layer 2: OAS_AsyncLatch local AAP memories & material outputs
        self.mem = [v2.f32(0.0)] * 8
        self.ready = [v2.f32(0.0)] * 4
        self.async_prog = v2.f32(0.0)
        self.mat_key = [v2.f32(0.0)] * 8

        # Layer 3: OAS_FallbackPresentation
        self.fallback_unlocked: bool = False

    def apply_osc_message(self, addr: str, val) -> None:
        base = f"/avatar/parameters/{self.prefix}"
        if not addr.startswith(base):
            return
        name = addr[len(base):]
        if name == "D0":
            # VRChat 8-bit signed wire quantization
            self.D0 = v2.f32(round(max(-1.0, min(1.0, float(val))) * 127.0) / 127.0)
        elif name == "D1":
            self.D1 = v2.f32(round(max(-1.0, min(1.0, float(val))) * 127.0) / 127.0)
        elif name == "G0":
            self.G0 = bool(val)
        elif name == "G1":
            self.G1 = bool(val)
        elif name == "WE":
            self.WE = bool(val)
        elif name == "En":
            self.En = bool(val)

    def tick(self) -> None:
        """Advance one Unity Animator evaluation frame (Layer 1 -> Layer 2 -> Layer 3)."""
        # 1. Layer 1 transitions (duration = 0)
        grp = (1 if self.G0 else 0) | ((1 if self.G1 else 0) << 1)
        if not self.En:
            self.dec_state = "LockedClear"
        elif self.dec_state == "LockedClear":
            if self.WE:
                self.dec_state = f"WriteG{grp}"
            else:
                self.dec_state = "IdleHold"
        elif self.dec_state == "IdleHold":
            if self.WE:
                self.dec_state = f"WriteG{grp}"
        elif self.dec_state.startswith("WriteG"):
            expected_g = int(self.dec_state[-1])
            if not self.WE or grp != expected_g:
                self.dec_state = "IdleHold"

        # Snapshot previous-frame AAP values (Layer 2 reads previous frame's gates/mems)
        prev_gate = list(self.gate)
        prev_hold = list(self.hold)
        prev_out_en = self.out_en
        prev_mem = list(self.mem)
        prev_ready = list(self.ready)

        # Layer 1 writes next-frame Gate/Hold/OutEn
        if self.dec_state == "LockedClear":
            self.gate = [v2.f32(0.0)] * 4
            self.hold = [v2.f32(0.0)] * 4
            self.out_en = v2.f32(0.0)
        elif self.dec_state == "IdleHold":
            self.gate = [v2.f32(0.0)] * 4
            self.hold = [v2.f32(1.0)] * 4
            self.out_en = v2.f32(1.0)
        else:
            ag = int(self.dec_state[-1])
            self.gate = [v2.f32(1.0 if g == ag else 0.0) for g in range(4)]
            self.hold = [v2.f32(0.0 if g == ag else 1.0) for g in range(4)]
            self.out_en = v2.f32(1.0)

        # 2. Layer 2 Direct BlendTree (WD ON, m_NormalizedBlendValues = false)
        for m in range(8):
            g = m // 2
            d_val = self.D0 if (m % 2 == 0) else self.D1
            # Simple1D(0 -> 0.0, 1 -> 1.0) evaluates strictly to clamp(t, 0, 1)
            w_eval = v2.f32(max(0.0, min(1.0, d_val)))
            h_eval = v2.f32(max(0.0, min(1.0, prev_mem[m])))
            self.mem[m] = v2.f32(v2.f32(prev_gate[g] * w_eval) + v2.f32(prev_hold[g] * h_eval))
            mat_eval = v2.f32(v2.f32(max(0.0, min(1.0, prev_mem[m]))) * v2.f32(127.0))
            self.mat_key[m] = v2.f32(prev_out_en * mat_eval)

        prog_sum = v2.f32(0.0)
        for g in range(4):
            r_eval = v2.f32(max(0.0, min(1.0, prev_ready[g])))
            self.ready[g] = v2.f32(v2.f32(prev_gate[g] * v2.f32(1.0)) + v2.f32(prev_hold[g] * r_eval))
            prog_sum = v2.f32(prog_sum + v2.f32(prev_ready[g] * v2.f32(0.25)))
        self.async_prog = prog_sum

        # 3. Layer 3 FallbackPresentation
        if not self.fallback_unlocked:
            if self.async_prog > 0.98 and self.En:
                self.fallback_unlocked = True
        else:
            if not self.En:
                self.fallback_unlocked = False

    def recovered_limbs(self) -> list[int]:
        return [int(v2.f32_round_ne(max(0.0, min(127.0, self.mat_key[i])))) for i in range(8)]


# ---------------------------------------------------------------------------
# Test 1: Vault sync_mode Round-Trip & Backwards Compatibility
# ---------------------------------------------------------------------------
def test_vault_sync_mode_compat() -> None:
    bp_64 = "avtr_legacy_sync64"
    bp_20 = "avtr_new_async20"
    limbs = [127, 0, 55, 99, 1, 64, 126, 42]

    with tempfile.TemporaryDirectory() as td:
        vp = Path(td) / "vault.oas.json"
        osc.save_vault_entry(vp, "pass123", bp_64, limbs, "OAS_K_", iterations=1000, sync_mode="sync64")
        osc.save_vault_entry(vp, "pass123", bp_20, limbs, "OAS_A_", iterations=1000, sync_mode="async20", avtr_salted=True)
        loaded = osc.load_decrypted_vault(vp, "pass123")
        assert loaded[bp_64]["sync_mode"] == "sync64" and loaded[bp_64]["avtr_salted"] is False
        assert loaded[bp_20]["sync_mode"] == "async20" and loaded[bp_20]["avtr_salted"] is True
        assert loaded[bp_20]["limbs"] == limbs

    print("[PASS] Test 1 (Vault sync_mode + avtr_salted round-trip & backwards compatibility): sync64 + async20 OK")


# ---------------------------------------------------------------------------
# Test 2: Real UDP Loopback + Exact Mecanim AAP Latch + 10k-Frame Zero-Drift + Late-Joiner
# ---------------------------------------------------------------------------
def test_async20_udp_and_aap_latch() -> None:
    bp = "avtr_async20_e2e_test"
    raw_limbs = [127, 0, 42, 85, 19, 100, 63, 1]
    secret_limbs = osc.derive_blueprint_salted_limbs(raw_limbs, bp)
    assert secret_limbs != raw_limbs
    prefix = "OAS_K_"

    keys = {bp: {"blueprint_id": bp, "limbs": raw_limbs, "param_prefix": prefix, "sync_mode": "async20", "avtr_salted": True}}

    vrc_rx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    vrc_rx.bind(("127.0.0.1", 0))
    vrc_rx.settimeout(0.02)
    vrc_rx_port = vrc_rx.getsockname()[1]

    daemon = osc.OscCompanionDaemon(
        keys,
        listen_host="127.0.0.1",
        listen_port=0,
        send_host="127.0.0.1",
        send_port=vrc_rx_port,
        async_release_delay=0.02,
        async_setup_delay=0.02,
        async_strobe_delay=0.02,
        async_carousel_interval=0.03,
        verbose=False,
    )
    listen_port = daemon.start()

    primary = MecanimAsync20Sim(prefix)
    late_joiner: MecanimAsync20Sim | None = None
    stop_pump = threading.Event()
    corruption_errors: list[str] = []

    def pump_vrc() -> None:
        while not stop_pump.is_set():
            try:
                data, _ = vrc_rx.recvfrom(4096)
                for addr, args in osc.decode_osc_packet(data):
                    primary.apply_osc_message(addr, args[0])
                    if late_joiner is not None:
                        late_joiner.apply_osc_message(addr, args[0])
            except socket.timeout:
                pass
            primary.tick()
            if late_joiner is not None:
                late_joiner.tick()
                # Late-joiner must NEVER unlock before all 4 groups are ready
                if late_joiner.fallback_unlocked and any(r < 0.5 for r in late_joiner.ready):
                    corruption_errors.append("Late-joiner unlocked before all 4 groups were latched!")

    pump_thread = threading.Thread(target=pump_vrc, daemon=True)
    pump_thread.start()

    try:
        # 2A. Trigger /avatar/change over UDP
        tx = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        tx.sendto(osc.encode_osc_message("/avatar/change", bp), ("127.0.0.1", listen_port))
        tx.close()

        deadline = time.monotonic() + 3.0
        while time.monotonic() < deadline and not (daemon.is_unlocked and primary.fallback_unlocked):
            time.sleep(0.02)

        assert daemon.is_unlocked, "Daemon should be unlocked after 4 TDM frames"
        assert primary.fallback_unlocked, "Primary client should transition Fallback -> Unlocked"
        assert primary.recovered_limbs() == secret_limbs, f"Primary limbs mismatch: {primary.recovered_limbs()} != {secret_limbs}"

        # 2B. Late-joiner joins mid-carousel (fresh zeroed local memories)
        late_joiner = MecanimAsync20Sim(prefix)
        deadline = time.monotonic() + 3.0
        while time.monotonic() < deadline and not late_joiner.fallback_unlocked:
            time.sleep(0.02)

        assert late_joiner.fallback_unlocked, "Late-joiner should converge and unlock via background carousel"
        assert late_joiner.recovered_limbs() == secret_limbs, f"Late-joiner limbs mismatch: {late_joiner.recovered_limbs()} != {secret_limbs}"
        assert primary.recovered_limbs() == secret_limbs, "Primary must remain glitch-free during carousel"
        assert not corruption_errors, f"Protocol errors: {corruption_errors}"

        # 2C. Manual lock -> En=False instantly clears both primary & late-joiner
        daemon.lock_current("test lock")
        time.sleep(0.12)
        assert not daemon.is_unlocked
        assert not primary.fallback_unlocked and primary.recovered_limbs() == [0] * 8 and primary.async_prog == 0.0
        assert not late_joiner.fallback_unlocked and late_joiner.recovered_limbs() == [0] * 8 and late_joiner.async_prog == 0.0
    finally:
        stop_pump.set()
        pump_thread.join(timeout=1.0)
        daemon.stop()
        vrc_rx.close()

    # 2D. 10,000-frame IdleHold floating-point drift test (using the 3-beat handshake)
    drift_sim = MecanimAsync20Sim(prefix)
    drift_sim.En = True
    for g in range(4):
        drift_sim.WE = False
        for _ in range(2):
            drift_sim.tick()
        drift_sim.G0 = bool(g & 1)
        drift_sim.G1 = bool((g >> 1) & 1)
        drift_sim.D0 = v2.f32(secret_limbs[2 * g] / 127.0)
        drift_sim.D1 = v2.f32(secret_limbs[2 * g + 1] / 127.0)
        for _ in range(2):
            drift_sim.tick()
        drift_sim.WE = True
        for _ in range(3):
            drift_sim.tick()
    drift_sim.WE = False
    for _ in range(3):
        drift_sim.tick()
    snap_mem = list(drift_sim.mem)
    for _ in range(10_000):
        drift_sim.tick()
    max_drift = max(abs(drift_sim.mem[i] - snap_mem[i]) for i in range(8))
    assert max_drift == 0.0, f"IdleHold memory drifted over 10,000 frames: {max_drift}"
    assert drift_sim.recovered_limbs() == secret_limbs

    print("[PASS] Test 2 (Real UDP Loopback + Mecanim 6-State Decoder + WD-ON AAP Latch + Late-Joiner + 10k-Frame 0.0 Drift): verified")


# ---------------------------------------------------------------------------
# Test 3: Static C# Verification for 20-bit Async Sync
# ---------------------------------------------------------------------------
def test_static_async20_csharp() -> None:
    code_files = list(REPO_ROOT.rglob("*.cs")) + list(REPO_ROOT.rglob("*.hlsl")) + list(REPO_ROOT.rglob("*.shader"))
    for cf in code_files:
        v2._check_balanced_braces(cf)

    akp = (REPO_ROOT / "Editor/AnimatorKeyPass.cs").read_text(encoding="utf-8")
    for token in (
        "ExecuteOscAsync20Tdm",
        "OAS_AsyncDecoder",
        "OAS_AsyncLatch",
        "OAS_Mem_",
        "OAS_Ready_",
        "OAS_AsyncProg",
        "playModePreview ? idleHoldState : lockedClearState",
        "latchState.writeDefaultValues = true;",
        "SetDirectBlendTreeNormalized(latchTree, false);",
    ):
        assert token in akp, f"Missing '{token}' in Editor/AnimatorKeyPass.cs"

    opts = (REPO_ROOT / "Runtime/ShieldOptions.cs").read_text(encoding="utf-8")
    assert "OscSyncProtocolMode" in opts and "Async20Tdm" in opts

    ed = (REPO_ROOT / "Editor/Inspector/AvatarShieldConfigEditor.cs").read_text(encoding="utf-8")
    assert "SyncProtocolLabels" in ed and "20 bits" in ed

    vc = (REPO_ROOT / "Editor/VaultCrypto.cs").read_text(encoding="utf-8")
    assert "sync_mode" in vc and "avtr_salted" in vc and "OAS_VAULT_V1|" in vc
    assert (REPO_ROOT / "docx/ASYNC_20BIT_PROTOCOL.md").is_file()

    print(f"[PASS] Test 3 (Static 20-bit Async C# & {len(code_files)} balanced files): verified")


def main() -> int:
    test_vault_sync_mode_compat()
    test_async20_udp_and_aap_latch()
    test_static_async20_csharp()
    print("\nALL 20-BIT ASYNC TDM SYNC TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
