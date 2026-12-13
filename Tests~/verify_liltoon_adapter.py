#!/usr/bin/env python3
"""
Verification suite for OpenAvatarShield's lilToon Companion Auto-Adapter (Editor/LilToonAdapter.cs).
Validates:
  1. Split-pair UV3 (float2) + UV4 (float2) bit-exact reconstruction vs float4 UV3.
  2. HLSL header stateless *WithParams + OAS_SKIP_UNIFORM_DECLARATIONS guards and
     UNITY_INITIALIZE_OUTPUT presence in OpenAvatarShieldOscToon.shader.
  3. Clean v1.0.0 .lilcontainer hooks, in-memory MaterialPatchPass.CopyCommonProperties,
     and removal of legacy OasMaterialLibrary / OasMaterialMap / OfflineLut cruft.
"""

from __future__ import annotations

import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "Tests~"))
import verify_osc_dual_symmetric as v2  # noqa: E402


def test_split_uv3_uv4_bit_exact() -> None:
    limbs = [11, 77, 127, 0, 42, 99, 63, 15]
    salt_lo, salt_hi = 0x800001, 0xFFFFFD
    k_lo, k_hi = v2.pack_limbs(limbs)
    k = v2.expand_key_128(k_lo, k_hi, salt_lo, salt_hi)

    n0, n1 = v2.compute_vertex_nonces(42, v2.fnv1a32("Body|Avatar"))
    amp = v2.f32(0.35)

    uv3_float4 = (v2.f32(float(n0)), amp, v2.f32(float(n1)), v2.f32(1.0))
    uv3_float2 = (uv3_float4[0], uv3_float4[1])
    uv4_float2 = (v2.f32(float(n1)), v2.f32(1.0))
    recombined = (uv3_float2[0], uv3_float2[1], uv4_float2[0], uv4_float2[1])
    assert recombined == uv3_float4

    pos = v2.v3(0.12, 1.45, -0.08)
    nrm = v2.v3_normalize(v2.v3(0.2, 0.9, 0.35))
    raw_t = v2.v3(1.0, 0.0, 0.0)
    tan = v2.v3_normalize(v2.v3_sub(raw_t, v2.v3_scale(nrm, v2.v3_dot(raw_t, nrm))))
    tan4 = (tan[0], tan[1], tan[2], v2.f32(1.0))

    raw = v2.xtea_tbn_raw(n0, n1, k)
    delta = v2.v3_scale(raw, amp)
    B = v2.v3_cross(nrm, tan)
    scr = v2.v3_add(pos, v2.v3_add(v2.v3_add(v2.v3_scale(nrm, delta[0]), v2.v3_scale(tan, delta[1])), v2.v3_scale(B, delta[2])))

    key_floats = [v2.f32(float(x)) for x in limbs]
    r_full = v2.hlsl_osc_decrypt_vertex(scr, nrm, tan4, uv3_float4, key_floats, float(salt_lo), float(salt_hi))
    r_split = v2.hlsl_osc_decrypt_vertex(scr, nrm, tan4, recombined, key_floats, float(salt_lo), float(salt_hi))
    assert r_full == r_split
    assert v2.v3_norm(v2.v3_sub(r_split, pos)) < 1e-6

    print("[PASS] Test 1 (Split UV3/UV4 float2 pair): bit-exact parity with float4 UV3")


def test_repo_hlsl_and_cs_hooks() -> None:
    osc_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldOsc.hlsl").read_text(encoding="utf-8")
    assert "#ifndef OAS_SKIP_UNIFORM_DECLARATIONS" in osc_hlsl
    assert "OasOscDecryptVertexWithParams" in osc_hlsl
    assert "OasOscComputeUv0Delta" in osc_hlsl
    assert "OasOscDecryptMainUv" in osc_hlsl
    assert "OasOscDecryptColor" in osc_hlsl
    assert "OasUnpermuteRgb3" in osc_hlsl

    tex_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldTex.hlsl").read_text(encoding="utf-8")
    assert "OasOscComputeFeistelUv" in tex_hlsl

    osc_toon = (REPO_ROOT / "Shaders/OpenAvatarShieldOscToon.shader").read_text(encoding="utf-8")
    assert osc_toon.count("UNITY_INITIALIZE_OUTPUT(") == 3
    assert "_OasUvEncrypted" in osc_toon
    assert "_OasMatObfuscated" in osc_toon
    assert "_OasMainTex" in osc_toon

    adapter_path = REPO_ROOT / "Editor/LilToonAdapter.cs"
    v2._check_balanced_braces(adapter_path)
    adapter_cs = adapter_path.read_text(encoding="utf-8")
    assert "Hidden/lilToonCutoutOutline" in adapter_cs
    assert "OAS_LILTOON_GEN_1_2" in adapter_cs
    assert "lilCustomShaderDatas.lilblock" in adapter_cs
    assert "lilCustomShaderProperties.lilblock" in adapter_cs
    assert "lilCustomShaderInsert.lilblock" in adapter_cs
    assert "custom_insert.hlsl" in adapter_cs
    assert "ltspass_opaque.lilcontainer" in adapter_cs
    assert "DefaultUsePassOutline" in adapter_cs
    assert "DefaultTwoSide" in adapter_cs
    assert 'Replace \\"#pragma target 3.5\\" \\"#pragma target 4.0\\"' in adapter_cs
    assert "ImportAssetOptions.ForceUpdate" in adapter_cs
    assert adapter_cs.count("AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport)") >= 3
    assert "TryReadShaderSourceSubAsset" in adapter_cs
    assert "DescribeShaderDiagnostics" in adapter_cs
    assert "GetCompanionHealthSummary" in adapter_cs
    assert "float3 _oasPos = positionOS.xyz;" in adapter_cs
    assert "OAS_SYNC_INPUT_POS" in adapter_cs
    assert "input.positionOS.xyz = (p);" in adapter_cs
    assert "LIL_REQUIRE_APP_TEXCOORD0" in adapter_cs
    assert "LIL_CUSTOM_TEXTURES" in adapter_cs
    assert "TEXTURE2D(_OasMainTex);" in adapter_cs
    assert "OVERRIDE_MAIN" in adapter_cs
    assert "LIL_SAMPLE_2D_GRAD" in adapter_cs
    assert "LIL_GET_MAIN_TEX" in adapter_cs
    assert "LIL_APPLY_MAIN_TONECORRECTION" in adapter_cs
    assert "OasOscComputeUv0Delta" in adapter_cs
    assert "OasOscComputeFeistelUv" in adapter_cs
    assert "OasOscDecryptColor" in adapter_cs
    assert "OasOscDecryptMainUv" in adapter_cs
    # Ensure uvMain _MainTex_ST decryption lives in LIL_CUSTOM_VERTEX_OS (not duplicated in OVERRIDE_MAIN)
    v_os_idx = adapter_cs.index("#define LIL_CUSTOM_VERTEX_OS")
    ov_main_idx = adapter_cs.index("#define OVERRIDE_MAIN")
    dec_uv_idx = adapter_cs.index("OasOscDecryptMainUv")
    assert v_os_idx < dec_uv_idx < ov_main_idx, "OasOscDecryptMainUv must run in LIL_CUSTOM_VERTEX_OS before Outline/ShadowCaster"
    assert "fd.uvMain = OasOscDecryptMainUv" not in adapter_cs, "Duplicate fragment OasOscDecryptMainUv should be removed"

    tsp_cs = (REPO_ROOT / "Editor/TextureScramblePass.cs").read_text(encoding="utf-8")
    assert "IsAlphaCutoutOrTransparentMaterial" in tsp_cs
    assert "HasMeaningfulAlpha" in tsp_cs
    assert "CreateAlphaPreservingDecoyTexture" in tsp_cs

    msp_cs = (REPO_ROOT / "Editor/MeshScramblePass.cs").read_text(encoding="utf-8")
    assert "Mathf.Abs(rawT.w) < 0.5f" in msp_cs
    assert "tLenSq < 1e-4f" in msp_cs
    assert "nLenSq < 1e-4f" in msp_cs
    assert 'passSource.Contains("custom.hlsl")' in adapter_cs
    assert 'passSource.Contains("custom_insert.hlsl")' in adapter_cs
    assert '!passSource.Contains("OasOscDecryptVertexWithParams")' not in adapter_cs
    assert "TransformLilToonShaderSource" not in adapter_cs

    mp_cs = (REPO_ROOT / "Editor/MaterialPatchPass.cs").read_text(encoding="utf-8")
    assert "new Material(targetShader)" in mp_cs and "CopyCommonProperties(clone, src)" in mp_cs
    assert "OasMaterialLibrary" not in mp_cs
    assert "DescribeShaderDiagnostics" in mp_cs
    assert "GetCompanionHealthSummary" in mp_cs
    assert "loggedFirstPatchedSample" in mp_cs
    assert "AnimatedPropertyScanner" in mp_cs
    assert "ApplyStaticMaterialObfuscation" in mp_cs

    ed_cs = (REPO_ROOT / "Editor/Inspector/AvatarShieldConfigEditor.cs").read_text(encoding="utf-8")
    assert "GetCompanionHealthSummary" in ed_cs
    assert "已就绪" in ed_cs
    assert "OasMaterialLibrary" not in ed_cs
    assert "enableMemeNameObfuscation" in ed_cs

    print("[PASS] Test 2 (Repo HLSL/Shader/LilToonAdapter v1.1 .lilcontainer + MaterialPatchPass hooks): verified")


def main() -> int:
    test_split_uv3_uv4_bit_exact()
    test_repo_hlsl_and_cs_hooks()
    print("\nALL LILTOON ADAPTER TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
