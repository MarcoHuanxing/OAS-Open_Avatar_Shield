using System;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Deterministic build-time secrets derived from SHA-256("OAS_V1|" + blueprintId + "|" + customSalt).
    /// </summary>
    internal sealed class ShieldSecrets
    {
        public string BlueprintId { get; }
        public byte[] Digest { get; }
        public int TargetKey { get; }          // Guaranteed in [1..255]; 0 is always locked/wrong.
        public int[] Perm { get; }             // Fisher-Yates bijection of [0..255].
        public Vector3[] LutOffsets { get; }   // 256 shuffled 3D TBN displacement vectors in [-1, 1]^3.
        public string ShortHashHex { get; }    // 8-char hex prefix for deterministic parameter naming.

        public ShieldSecrets(
            string blueprintId,
            byte[] digest,
            int targetKey,
            int[] perm,
            Vector3[] lutOffsets,
            string shortHashHex)
        {
            BlueprintId = blueprintId;
            Digest = digest;
            TargetKey = targetKey;
            Perm = perm;
            LutOffsets = lutOffsets;
            ShortHashHex = shortHashHex;
        }
    }

    internal static class KeyDerivation
    {
        private const float MinVectorNorm = 0.35f;

        /// <summary>
        /// Portable 64-bit SplitMix64 PRNG (bit-exact across C# and Python test suite).
        /// </summary>
        internal struct SplitMix64
        {
            private ulong _state;

            public SplitMix64(ulong seed)
            {
                _state = seed;
            }

            public ulong NextU64()
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }

            public float NextSignedFloat()
            {
                // Top 24 bits -> [0, 1) -> [-1, 1)
                uint bits = (uint)(NextU64() >> 40);
                float u = bits / 16777216.0f;
                return u * 2.0f - 1.0f;
            }
        }

        public static ShieldSecrets DeriveBuildSecrets(string blueprintId, string customSalt)
        {
            string normalizedBp = (blueprintId ?? string.Empty).Trim();
            string normalizedSalt = (customSalt ?? string.Empty).Trim();
            string payload = "OAS_V1|" + normalizedBp + "|" + normalizedSalt;

            byte[] digest;
            using (var sha = SHA256.Create())
            {
                digest = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
            }

            // Guarantee TargetKey in [1..255] so default material _OasKey=0 never decrypts.
            int targetKey = (digest[0] % 255) + 1;

            ulong seed0 = ReadU64LE(digest, 0);
            ulong seed1 = ReadU64LE(digest, 8);
            var rng = new SplitMix64(seed0 ^ (seed1 * 0x9E3779B97F4A7C15UL));

            // 1. Fisher-Yates shuffle for the 256-entry mapping table.
            int[] perm = new int[256];
            for (int i = 0; i < 256; i++)
            {
                perm[i] = i;
            }
            for (int i = 255; i > 0; i--)
            {
                int j = (int)(rng.NextU64() % (ulong)(i + 1));
                int tmp = perm[i];
                perm[i] = perm[j];
                perm[j] = tmp;
            }

            // 2. Generate 256 base vectors with norm >= MinVectorNorm, stored in shuffled order.
            var baseVecs = new Vector3[256];
            for (int i = 0; i < 256; i++)
            {
                Vector3 v;
                int guard = 0;
                do
                {
                    v = new Vector3(rng.NextSignedFloat(), rng.NextSignedFloat(), rng.NextSignedFloat());
                    guard++;
                }
                while (v.magnitude < MinVectorNorm && guard < 32);

                if (v.magnitude < MinVectorNorm)
                {
                    v = new Vector3(0.5f, 0.5f, 0.5f);
                }
                baseVecs[i] = v;
            }

            var lutOffsets = new Vector3[256];
            for (int i = 0; i < 256; i++)
            {
                lutOffsets[i] = baseVecs[perm[i]];
            }

            var hex = new StringBuilder(8);
            for (int i = 0; i < 4; i++)
            {
                hex.Append(digest[16 + i].ToString("x2"));
            }

            return new ShieldSecrets(normalizedBp, digest, targetKey, perm, lutOffsets, hex.ToString());
        }

        /// <summary>
        /// Build a 256x1 RGBAFloat Point-filtered Texture2D (4 KB VRAM, 0 CRTs).
        /// </summary>
        public static Texture2D CreatePermLutTexture(ShieldSecrets secrets)
        {
            var tex = new Texture2D(256, 1, TextureFormat.RGBAFloat, mipChain: false, linear: true)
            {
                name = "OAS_PermLUT_" + secrets.ShortHashHex,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };

            var pixels = new Color[256];
            for (int i = 0; i < 256; i++)
            {
                Vector3 v = secrets.LutOffsets[i];
                pixels[i] = new Color(v.x, v.y, v.z, secrets.Perm[i] / 255.0f);
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        /// <summary>
        /// Compute deterministic per-vertex 2-tap mapping table slots (s1, s2) in [0..255].
        /// </summary>
        public static (byte s1, byte s2) ComputeVertexSlots(int vertexIndex, uint meshSalt, int[] perm)
        {
            uint h = unchecked((uint)vertexIndex * 2654435761u ^ meshSalt);
            h ^= h >> 16;
            h = unchecked(h * 0x7FEB352Du);
            h ^= h >> 15;
            byte s1 = (byte)perm[h & 255u];
            byte s2 = (byte)perm[(h >> 8) & 255u];
            return (s1, s2);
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

        private static ulong ReadU64LE(byte[] buf, int offset)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++)
            {
                v |= ((ulong)buf[offset + i]) << (i * 8);
            }
            return v;
        }
    }
}
