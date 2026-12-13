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
