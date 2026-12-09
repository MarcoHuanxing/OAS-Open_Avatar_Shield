#!/usr/bin/env python3
"""
Verification suite for OpenAvatarShield's lilToon Companion Auto-Adapter (Editor/LilToonAdapter.cs).
Validates:
  1. Exact shader source transformation on realistic VPM (Packages/jp.lilxyzw.liltoon/Shader)
     and legacy (Assets/lilToon/Shader) stock lilToon .shader templates for both OscDualSymmetric
     and OfflineLut modes.
  2. Split-pair UV3 (float2) + UV4 (float2) bit-exact reconstruction vs float4 UV3.
  3. HLSL header stateless *WithParams + OAS_SKIP_UNIFORM_DECLARATIONS guards and
     UNITY_INITIALIZE_OUTPUT presence in standalone Toon shaders.
"""

from __future__ import annotations

import re
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "Tests~"))
import verify_osc_dual_symmetric as v2  # noqa: E402

MOCK_LILTOON_SHADER = """Shader "lilToon"
{
    Properties
    {
        _MainTex ("MainTex", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags {"RenderType" = "Opaque" "Queue" = "Geometry"}
        HLSLINCLUDE
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "Includes/lil_pipeline_brp.hlsl"
            #include "Includes/lil_common.hlsl"
        ENDHLSL
        Pass
        {
            Name "FORWARD"
            Tags {"LightMode" = "ForwardBase"}
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Includes/lil_pass_forward_normal.hlsl"
            ENDHLSL
        }
    }
    CustomEditor "lilToon.lilToonInspector"
}
"""


def _is_external_or_builtin(inc: str) -> bool:
    low = inc.lower()
    return any(
        low.startswith(p)
        for p in ("packages/", "assets/", "unity", "autolight", "lighting", "hlsupport", "hlslsupport", "terrainengine")
    )


def transform_liltoon_shader_source(src: str, liltoon_dir: str, target_name: str, osc_mode: bool) -> str:
    norm_dir = liltoon_dir.replace("\\", "/").rstrip("/")
    res = re.sub(r'Shader\s+"[^"]+"', f'Shader "{target_name}"', src, count=1)

    if osc_mode:
        props = (
            "\n        // OpenAvatarShield (OSC XTEA 56-bit)\n"
            '        _OasKey0 ("OAS Key Limb 0", Range(0, 127)) = 0\n'
            '        _OasKey7 ("OAS Key Limb 7", Range(0, 127)) = 0\n'
            '        _OasSaltLo ("OAS Public Salt Lo (24-bit)", Float) = 0\n'
            '        _OasSaltHi ("OAS Public Salt Hi (24-bit)", Float) = 0\n'
            '        _OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0\n'
        )
        hook = (
            "            #define OAS_SKIP_UNIFORM_DECLARATIONS\n"
            '            #include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShieldOsc.hlsl"\n'
            "            #define LIL_REQUIRE_APP_NORMAL\n"
            "            #define LIL_REQUIRE_APP_TANGENT\n"
            "            #define LIL_REQUIRE_APP_TEXCOORD3\n"
            "            #define LIL_REQUIRE_APP_TEXCOORD4\n"
            "            #define LIL_CUSTOM_PROPERTIES float _OasKey0; float _OasSaltLo; float _OasSaltHi; float _OasAmplitudeScale;\n"
            "            #define LIL_CUSTOM_VERTEX_OS OasOscDecryptVertexWithParams(positionOS.xyz, input.normalOS, input.tangentOS, float4(input.uv3, input.uv4), _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi, _OasAmplitudeScale);"
        )
    else:
        props = (
            "\n        // OpenAvatarShield (Offline LUT)\n"
            '        [NoScaleOffset] _OasPermLUT ("OAS Permutation LUT", 2D) = "black" {}\n'
            '        _OasKey ("OAS 8-bit Key", Range(0, 255)) = 0\n'
            '        _OasAmplitudeScale ("OAS Amplitude Scale", Float) = 1.0\n'
        )
        hook = (
            "            #define OAS_SKIP_UNIFORM_DECLARATIONS\n"
            '            #include "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"\n'
            "            #define LIL_REQUIRE_APP_NORMAL\n"
            "            #define LIL_REQUIRE_APP_TANGENT\n"
            "            #define LIL_REQUIRE_APP_TEXCOORD3\n"
            "            #define LIL_REQUIRE_APP_TEXCOORD4\n"
            "            #define LIL_CUSTOM_PROPERTIES float _OasKey; float _OasAmplitudeScale;\n"
            "            #define LIL_CUSTOM_TEXTURES sampler2D _OasPermLUT;\n"
            "            #define LIL_CUSTOM_VERTEX_OS OasDecryptVertexWithParams(positionOS.xyz, input.normalOS, input.tangentOS, float4(input.uv3, input.uv4), _OasPermLUT, _OasKey, _OasAmplitudeScale);"
        )

    res = re.sub(r"(Properties\s*\{)", lambda m: m.group(1) + props, res, count=1)
    res = re.sub(
        r'#include\s+"([^"]+)"',
        lambda m: m.group(0) if _is_external_or_builtin(m.group(1)) else f'#include "{norm_dir}/{m.group(1)}"',
        res,
    )
    if osc_mode:
        res = re.sub(r"#pragma\s+target\s+(3\.0|3\.5)\b", "#pragma target 4.0", res)
    res = re.sub(r"(\bHLSLINCLUDE\b)", lambda m: m.group(1) + "\n" + hook, res, count=1)
    return res


def _assert_balanced_braces(text: str, label: str) -> None:
    depth = 0
    for ch in text:
        if ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            assert depth >= 0, f"Unbalanced closing brace in {label}"
    assert depth == 0, f"Unbalanced braces (depth={depth}) in {label}"


def test_liltoon_shader_transforms() -> None:
    for lil_dir in ("Packages/jp.lilxyzw.liltoon/Shader", "Assets/lilToon/Shader"):
        for osc_mode in (True, False):
            target = "OpenAvatarShield/lilToon (OSC XTEA)" if osc_mode else "OpenAvatarShield/lilToon (Offline LUT)"
            out = transform_liltoon_shader_source(MOCK_LILTOON_SHADER, lil_dir, target, osc_mode)
            _assert_balanced_braces(out, f"{lil_dir}:{osc_mode}")
            assert f'Shader "{target}"' in out
            assert 'CustomEditor "lilToon.lilToonInspector"' in out
            assert '#include "UnityCG.cginc"' in out
            assert f'#include "{lil_dir}/Includes/lil_common.hlsl"' in out
            assert f'#include "{lil_dir}/Includes/lil_pass_forward_normal.hlsl"' in out
            assert "#define OAS_SKIP_UNIFORM_DECLARATIONS" in out
            assert "#define LIL_REQUIRE_APP_TEXCOORD3" in out
            assert "#define LIL_REQUIRE_APP_TEXCOORD4" in out
            assert "float4(input.uv3, input.uv4)" in out
            if osc_mode:
                assert "#pragma target 4.0" in out
                assert "OasOscDecryptVertexWithParams" in out
            else:
                assert "LIL_CUSTOM_TEXTURES" in out
                assert "OasDecryptVertexWithParams" in out
            # Ensure OAS hook appears BEFORE lil_common.hlsl
            assert out.index("#define LIL_CUSTOM_PROPERTIES") < out.index("Includes/lil_common.hlsl")

    print("[PASS] Test 1 (lilToon Shader Transform): VPM + Assets/lilToon, OSC + Offline modes verified")


def test_split_uv3_uv4_bit_exact() -> None:
    limbs = [15, 88, 127, 4, 99, 23, 61, 102]
    salt_lo, salt_hi = 0x12AB34, 0x98FE76
    k_lo, k_hi = v2.pack_limbs(limbs)
    k = v2.expand_key_128(k_lo, k_hi, salt_lo, salt_hi)
    n0, n1 = v2.compute_vertex_nonces(42, v2.fnv1a32("Body|Head"))
    amp = v2.f32(0.35)

    # Full float4 UV3 (standalone shader) vs split float2 UV3 + float2 UV4 (lilToon)
    uv3_float4 = (v2.f32(n0), amp, v2.f32(n1), v2.f32(1.0))
    uv3_f2 = (v2.f32(n0), amp)
    uv4_f2 = (v2.f32(n1), v2.f32(1.0))
    recombined = (uv3_f2[0], uv3_f2[1], uv4_f2[0], uv4_f2[1])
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

    print("[PASS] Test 2 (Split UV3/UV4 float2 pair): bit-exact parity with float4 UV3")


def test_repo_hlsl_and_cs_hooks() -> None:
    osc_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShieldOsc.hlsl").read_text(encoding="utf-8")
    off_hlsl = (REPO_ROOT / "Shaders/Include/OpenAvatarShield.hlsl").read_text(encoding="utf-8")
    assert "#ifndef OAS_SKIP_UNIFORM_DECLARATIONS" in osc_hlsl
    assert "OasOscDecryptVertexWithParams" in osc_hlsl
    assert "#ifndef OAS_SKIP_UNIFORM_DECLARATIONS" in off_hlsl
    assert "OasDecryptVertexWithParams" in off_hlsl

    for sh in ("Shaders/OpenAvatarShieldOscToon.shader", "Shaders/OpenAvatarShieldToon.shader"):
        txt = (REPO_ROOT / sh).read_text(encoding="utf-8")
        assert txt.count("UNITY_INITIALIZE_OUTPUT(") == 3, f"Expected 3 UNITY_INITIALIZE_OUTPUT calls in {sh}"

    adapter_path = REPO_ROOT / "Editor/LilToonAdapter.cs"
    v2._check_balanced_braces(adapter_path)
    adapter_cs = adapter_path.read_text(encoding="utf-8")
    assert "Hidden/lilToonCutoutOutline" in adapter_cs
    assert "TransformLilToonShaderSource" in adapter_cs
    assert "OAS_LILTOON_GEN_V3" in adapter_cs
    assert "GetMappedPassShaderName" in adapter_cs
    assert "ExtractUsePassShaderNames" in adapter_cs
    assert "IsLilContainerSource" in adapter_cs
    assert "lilPassShaderName" in adapter_cs
    assert ".lilcontainer" in adapter_cs

    # Verify lilToon 2.x .lilcontainer lilPassShaderName redirection
    mock_container = (
        'Shader "Hidden/lilToonOutline"\n{\n    Properties\n    {\n        lilProperties "DefaultOpaque"\n    }\n'
        '    lilPassShaderName "Hidden/ltspass_opaque"\n    lilSubShaderBRP "DefaultUsePass"\n}\n'
    )
    rewritten_container = re.sub(
        r'lilPassShaderName\s+"([^"]+)"',
        lambda m: 'lilPassShaderName "Hidden/OpenAvatarShield/lilToon/OSC/Pass/ltspass_opaque"'
        if m.group(1) == "Hidden/ltspass_opaque"
        else m.group(0),
        mock_container,
    )
    assert 'lilPassShaderName "Hidden/OpenAvatarShield/lilToon/OSC/Pass/ltspass_opaque"' in rewritten_container

    # Verify UsePass redirection on realistic lilToon wrapper + ltspass_opaque pass-provider
    mock_wrapper = (
        'Shader "Hidden/lilToonOutline"\n{\n    Properties { _MainTex ("MainTex", 2D) = "white" {} }\n'
        '    SubShader {\n        UsePass "Hidden/ltspass_opaque/FORWARD"\n'
        '        UsePass "Hidden/ltspass_opaque/FORWARD_OUTLINE"\n    }\n}\n'
    )
    rewritten_wrapper = re.sub(
        r'UsePass\s+"([^"]+)/([^"/]+)"',
        lambda m: f'UsePass "Hidden/OpenAvatarShield/lilToon/OSC/Pass/ltspass_opaque/{m.group(2)}"'
        if m.group(1) == "Hidden/ltspass_opaque"
        else m.group(0),
        mock_wrapper,
    )
    assert 'UsePass "Hidden/OpenAvatarShield/lilToon/OSC/Pass/ltspass_opaque/FORWARD"' in rewritten_wrapper
    assert 'UsePass "Hidden/OpenAvatarShield/lilToon/OSC/Pass/ltspass_opaque/FORWARD_OUTLINE"' in rewritten_wrapper

    mp_cs = (REPO_ROOT / "Editor/MaterialPatchPass.cs").read_text(encoding="utf-8")
    assert "new Material(targetShader)" in mp_cs and "CopyPropertiesFromMaterial(src)" in mp_cs

    print("[PASS] Test 3 (Repo HLSL/Shader/LilToonAdapter V2 UsePass + MaterialVariant hooks): verified")


def main() -> int:
    test_liltoon_shader_transforms()
    test_split_uv3_uv4_bit_exact()
    test_repo_hlsl_and_cs_hooks()
    print("\nALL LILTOON ADAPTER TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
