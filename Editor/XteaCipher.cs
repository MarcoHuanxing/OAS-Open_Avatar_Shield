using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Bit-exact C# mirror of Shaders/Include/OpenAvatarShieldOsc.hlsl (16-round XTEA-64/128).
    /// Zero LUT textures, zero CRTs — 56-bit OSC key expands with 24-bit public salts into 128-bit XTEA key.
    /// </summary>
    internal static class XteaCipher
    {
        private const uint Delta = 0x9E3779B9u;

        /// <summary>
        /// Generate a cryptographically random non-zero 56-bit key represented as 8 x 7-bit limbs [0..127].
        /// </summary>
        public static byte[] GenerateRandomKey56()
        {
            var limbs = new byte[8];
            using (var rng = RandomNumberGenerator.Create())
            {
                while (true)
                {
                    rng.GetBytes(limbs);
                    bool anyNonZero = false;
                    for (int i = 0; i < 8; i++)
                    {
                        limbs[i] = (byte)(limbs[i] & 0x7F);
                        if (limbs[i] != 0)
                        {
                            anyNonZero = true;
                        }
                    }
                    if (anyNonZero)
                    {
                        return limbs;
                    }
                }
            }
        }

        /// <summary>
        /// Returns true when blueprintId is an official VRChat avatar ID (avtr_...).
        /// </summary>
        public static bool IsOfficialBlueprintId(string blueprintId)
        {
            if (string.IsNullOrWhiteSpace(blueprintId))
            {
                return false;
            }
            string trimmed = blueprintId.Trim();
            return trimmed.StartsWith("avtr_", StringComparison.OrdinalIgnoreCase) && trimmed.Length >= 12;
        }

        /// <summary>
        /// Cryptographically binds the 56-bit key limbs to the official avtr_ blueprintId via
        /// HMAC-SHA256(key=rawLimbs[0..7], msg="OAS_AVTR_SALT_V1|" + blueprintId).
        /// Prevents key reuse across different avatars from causing cross-avatar leakage.
        /// Bit-exact with derive_blueprint_salted_limbs() in Companion/oas_osc_companion.py.
        /// </summary>
        public static byte[] DeriveBlueprintSaltedLimbs(byte[] rawLimbs, string blueprintId)
        {
            if (rawLimbs == null || rawLimbs.Length != 8)
            {
                throw new ArgumentException("rawLimbs must contain exactly 8 7-bit values.");
            }

            var keyBytes = new byte[8];
            for (int i = 0; i < 8; i++)
            {
                keyBytes[i] = (byte)(rawLimbs[i] & 0x7F);
            }

            string bp = (blueprintId ?? string.Empty).Trim();
            byte[] msgBytes = Encoding.UTF8.GetBytes("OAS_AVTR_SALT_V1|" + bp);
            byte[] digest;
            using (var hmac = new HMACSHA256(keyBytes))
            {
                digest = hmac.ComputeHash(msgBytes);
            }

            var derived = new byte[8];
            bool anyNonZero = false;
            for (int i = 0; i < 8; i++)
            {
                derived[i] = (byte)(digest[i] & 0x7F);
                if (derived[i] != 0)
                {
                    anyNonZero = true;
                }
            }
            if (!anyNonZero)
            {
                derived[0] = 1;
            }
            return derived;
        }

        /// <summary>
        /// Mixes a SHA-256 digest of blueprintId into the two 24-bit public salts.
        /// </summary>
        public static (uint saltLo, uint saltHi) MixBlueprintIntoPublicSalts24(
            uint randSaltLo,
            uint randSaltHi,
            string blueprintId)
        {
            string bp = (blueprintId ?? string.Empty).Trim();
            byte[] hash;
            using (var sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes("OAS_BP_PUB_SALT_V1|" + bp));
            }
            uint bpLo = (uint)(hash[0] | (hash[1] << 8) | (hash[2] << 16)) & 0xFFFFFFu;
            uint bpHi = (uint)(hash[3] | (hash[4] << 8) | (hash[5] << 16)) & 0xFFFFFFu;
            return ((randSaltLo ^ bpLo) & 0xFFFFFFu, (randSaltHi ^ bpHi) & 0xFFFFFFu);
        }

        /// <summary>
        /// Generate two cryptographically random 24-bit public salts [0..0xFFFFFF] (exact in IEEE-754 float32).
        /// </summary>
        public static (uint saltLo, uint saltHi) GeneratePublicSalts24()
        {
            var buf = new byte[6];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(buf);
            }
            uint lo = (uint)(buf[0] | (buf[1] << 8) | (buf[2] << 16)) & 0xFFFFFFu;
            uint hi = (uint)(buf[3] | (buf[4] << 8) | (buf[5] << 16)) & 0xFFFFFFu;
            return (lo, hi);
        }

        public static (uint kLo, uint kHi) PackLimbs(byte[] limbs)
        {
            if (limbs == null || limbs.Length != 8)
            {
                throw new ArgumentException("56-bit OSC key requires exactly 8 7-bit limbs.");
            }
            uint l0 = (uint)(limbs[0] & 0x7F);
            uint l1 = (uint)(limbs[1] & 0x7F);
            uint l2 = (uint)(limbs[2] & 0x7F);
            uint l3 = (uint)(limbs[3] & 0x7F);
            uint l4 = (uint)(limbs[4] & 0x7F);
            uint l5 = (uint)(limbs[5] & 0x7F);
            uint l6 = (uint)(limbs[6] & 0x7F);
            uint l7 = (uint)(limbs[7] & 0x7F);

            uint kLo = l0 | (l1 << 7) | (l2 << 14) | (l3 << 21);
            uint kHi = l4 | (l5 << 7) | (l6 << 14) | (l7 << 21);
            return (kLo, kHi);
        }

        public static (uint k0, uint k1, uint k2, uint k3) ExpandKey128(
            uint kLo,
            uint kHi,
            uint saltLo,
            uint saltHi)
        {
            saltLo &= 0xFFFFFFu;
            saltHi &= 0xFFFFFFu;

            uint k0 = kLo ^ (saltLo << 4);
            uint k1 = kHi ^ (saltHi << 4);
            uint k2 = ((kLo << 13) | (kHi >> 15)) ^ 0xA5A5F00Du ^ saltHi;
            uint k3 = ((kHi << 11) | (kLo >> 17)) ^ 0x5A5A1337u ^ saltLo;
            return (k0, k1, k2, k3);
        }

        /// <summary>
        /// Deterministic per-vertex 24-bit nonces (exact in IEEE-754 float32 UV3.x / UV3.z).
        /// </summary>
        public static (uint nonce0, uint nonce1) ComputeVertexNonces(int vertexIndex, uint meshSalt)
        {
            uint h0 = unchecked((uint)vertexIndex * 2654435761u ^ meshSalt);
            h0 ^= h0 >> 16;
            h0 = unchecked(h0 * 0x7FEB352Du);
            h0 ^= h0 >> 15;

            uint h1 = unchecked(h0 * 0x846CA68Bu ^ (meshSalt + Delta));
            h1 ^= h1 >> 16;

            return (h0 & 0xFFFFFFu, h1 & 0xFFFFFFu);
        }

        public static Vector3 ComputeTbnDisplacement(
            uint nonce0,
            uint nonce1,
            uint k0,
            uint k1,
            uint k2,
            uint k3)
        {
            uint v0 = nonce0 & 0xFFFFFFu;
            uint v1 = nonce1 & 0xFFFFFFu;
            uint sum = 0u;

            for (int r = 0; r < 16; r++)
            {
                v0 = unchecked(v0 + ((((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + SelectKey(k0, k1, k2, k3, sum & 3u))));
                sum = unchecked(sum + Delta);
                v1 = unchecked(v1 + ((((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + SelectKey(k0, k1, k2, k3, (sum >> 11) & 3u))));
            }

            uint u0 = v0 & 0x1FFFFFu;
            uint u1 = ((v0 >> 21) | ((v1 & 0x3FFu) << 11)) & 0x1FFFFFu;
            uint u2 = (v1 >> 10) & 0x1FFFFFu;

            const float scale = 2.0f / 2097151.0f;
            return new Vector3(
                u0 * scale - 1.0f,
                u1 * scale - 1.0f,
                u2 * scale - 1.0f);
        }

        private static (uint v0, uint v1) Xtea16Raw(uint v0, uint v1, uint k0, uint k1, uint k2, uint k3)
        {
            uint sum = 0u;
            for (int r = 0; r < 16; r++)
            {
                v0 = unchecked(v0 + ((((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + SelectKey(k0, k1, k2, k3, sum & 3u))));
                sum = unchecked(sum + Delta);
                v1 = unchecked(v1 + ((((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + SelectKey(k0, k1, k2, k3, (sum >> 11) & 3u))));
            }
            return (v0, v1);
        }

        /// <summary>
        /// Bit-exact C# mirror of OasOscComputeUv0Delta in OpenAvatarShieldOsc.hlsl.
        /// Reversible per-vertex UV0 delta in [-0.5, +0.5].
        /// </summary>
        public static Vector2 ComputeUv0Delta(uint nonce0, uint nonce1, uint k0, uint k1, uint k2, uint k3)
        {
            uint n0 = (nonce0 & 0xFFFFFFu) ^ 0x55AA33u;
            uint n1 = (nonce1 & 0xFFFFFFu) ^ 0xAA55CCu;
            var (c0, c1) = Xtea16Raw(n0, n1, k0, k1, k2, k3);
            uint u0 = c0 & 0x1FFFFFu;
            uint u1 = c1 & 0x1FFFFFu;
            const float scale = 1.0f / 2097151.0f;
            return new Vector2(u0 * scale - 0.5f, u1 * scale - 0.5f);
        }

        /// <summary>
        /// Bit-exact C# mirror of OasOscDecryptMainUv in OpenAvatarShieldOsc.hlsl.
        /// Returns affine (kScale, kOffset) applied to _MainTex scale & offset.
        /// </summary>
        public static (Vector2 kScale, Vector2 kOffset) ComputeMainUvTransform(uint k0, uint k1, uint k2, uint k3)
        {
            var (c0, c1) = Xtea16Raw(0x4D545354u, 0x13572468u, k0, k1, k2, k3);
            float sxMag = 0.45f + ((c0 & 0xFFFFu) / 65535.0f) * 1.90f;
            float syMag = 0.45f + (((c0 >> 16) & 0xFFFFu) / 65535.0f) * 1.90f;
            float kx = ((c1 & 1u) != 0u) ? -sxMag : sxMag;
            float ky = ((c1 & 2u) != 0u) ? -syMag : syMag;
            float ox = (((c1 >> 2) & 0x7FFFu) / 32767.0f) * 4.0f - 2.0f;
            float oy = (((c1 >> 17) & 0x7FFFu) / 32767.0f) * 4.0f - 2.0f;
            return (new Vector2(kx, ky), new Vector2(ox, oy));
        }

        /// <summary>
        /// Bit-exact C# mirror of OasOscDecryptColor in OpenAvatarShieldOsc.hlsl.
        /// Works losslessly in both Linear and Gamma color spaces; falls back to permute-only for HDR.
        /// </summary>
        public static Color ObfuscateColor(
            Color origColor,
            bool isLinearColorSpace,
            uint slotId,
            uint k0,
            uint k1,
            uint k2,
            uint k3,
            out bool usedFlip)
        {
            var (c0, c1) = Xtea16Raw(0x434F4C52u ^ slotId, unchecked(Delta * slotId), k0, k1, k2, k3);
            uint perm = c0 % 6u;
            uint flip = c1 & 7u;
            if (flip == 0u)
            {
                flip = 5u;
            }

            Color work = isLinearColorSpace ? origColor.linear : origColor;
            bool isLdr = work.r >= 0f && work.r <= 1f && work.g >= 0f && work.g <= 1f && work.b >= 0f && work.b <= 1f;
            usedFlip = isLdr;

            float r = work.r;
            float g = work.g;
            float b = work.b;
            if (isLdr)
            {
                if ((flip & 1u) != 0u) r = 1.0f - r;
                if ((flip & 2u) != 0u) g = 1.0f - g;
                if ((flip & 4u) != 0u) b = 1.0f - b;
            }

            Color permuted = PermuteRgbFloat(r, g, b, origColor.a, perm);
            Color stored = isLinearColorSpace ? permuted.gamma : permuted;
            stored.a = origColor.a;
            return stored;
        }

        internal static Color PermuteRgbFloat(float r, float g, float b, float a, uint p)
        {
            switch (p)
            {
                case 1u: return new Color(r, b, g, a);
                case 2u: return new Color(g, r, b, a);
                case 3u: return new Color(g, b, r, a);
                case 4u: return new Color(b, r, g, a);
                case 5u: return new Color(b, g, r, a);
                default: return new Color(r, g, b, a);
            }
        }

        /// <summary>
        /// Deterministic 32-bit FNV-1a hash for per-mesh salt derivation.
        /// </summary>
        public static uint Fnv1a32(string text)
        {
            uint hash = 2166136261u;
            if (string.IsNullOrEmpty(text))
            {
                return hash;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash = unchecked(hash * 16777619u);
            }
            return hash;
        }

        private static uint SelectKey(uint k0, uint k1, uint k2, uint k3, uint idx)
        {
            switch (idx & 3u)
            {
                case 0u: return k0;
                case 1u: return k1;
                case 2u: return k2;
                default: return k3;
            }
        }
    }
}
