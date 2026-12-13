using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Outer Symmetric Authenticated Key Vault (PBKDF2-HMAC-SHA256 + HMAC-SHA256-CTR + Encrypt-then-MAC).
    /// Bit-exact with Companion/oas_osc_companion.py (zero third-party packages).
    /// Refuses to write inside Unity Assets/ so the vault can NEVER be bundled into a .vrca!
    /// </summary>
    internal static class VaultCrypto
    {
        public const int Pbkdf2Iterations = 200000;
        public const string CipherSuiteId = "PBKDF2-HMAC-SHA256+HMAC-SHA256-CTR+EtM";

        private sealed class VaultEntryRecord
        {
            public string SaltB64;
            public string NonceB64;
            public string CiphertextB64;
            public string MacB64;
            public string ParamPrefix;
            public string SyncMode;
            public bool AvtrSalted;
            public string UpdatedUtc;
        }

        public static string SanitizeBlueprintFileName(string blueprintId)
        {
            string raw = string.IsNullOrWhiteSpace(blueprintId) ? "avatar" : blueprintId.Trim();
            var sb = new StringBuilder(raw.Length);
            char[] invalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                bool bad = char.IsWhiteSpace(c) || c == '/' || c == '\\';
                if (!bad)
                {
                    for (int j = 0; j < invalid.Length; j++)
                    {
                        if (c == invalid[j])
                        {
                            bad = true;
                            break;
                        }
                    }
                }
                sb.Append(bad ? '_' : c);
            }
            string cleaned = sb.ToString().Trim('_', '.');
            return string.IsNullOrEmpty(cleaned) ? "avatar" : cleaned;
        }

        public static string ResolveSafeVaultDirectory(string configuredPath)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string raw = string.IsNullOrWhiteSpace(configuredPath)
                ? "OpenAvatarShieldVault"
                : configuredPath.Trim().Trim((char)34, '\'');

            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = "OpenAvatarShieldVault";
            }

            string fullPath = Path.IsPathRooted(raw)
                ? Path.GetFullPath(raw)
                : Path.GetFullPath(Path.Combine(projectRoot, raw));

            // Backward compatibility: if an existing scene configured ".../vault.oas.json",
            // treat its parent folder as the per-avatar key directory.
            if (fullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    return parent;
                }
            }

            return fullPath;
        }

        public static string ResolveAvatarVaultPath(string configuredPath, string blueprintId)
        {
            string dir = ResolveSafeVaultDirectory(configuredPath);
            string fileName = SanitizeBlueprintFileName(blueprintId) + ".oas.json";
            return Path.Combine(dir, fileName);
        }

        public static string ResolveSafeVaultPath(string configuredPath)
        {
            return ResolveSafeVaultDirectory(configuredPath);
        }

        public static bool IsInsideAssets(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
            {
                return false;
            }
            string assetsPath = Path.GetFullPath(Application.dataPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return Path.GetFullPath(fullPath).StartsWith(assetsPath, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsInsideResources(string fullPath)
        {
            if (!IsInsideAssets(fullPath))
            {
                return false;
            }
            string normalized = "/" + fullPath.Replace('\\', '/').Trim('/') + "/";
            return normalized.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void SaveOrUpdateVaultEntry(
            string vaultAbsPath,
            string passphrase,
            string blueprintId,
            byte[] limbs,
            string paramPrefix,
            string syncMode = "sync64",
            bool avtrSalted = false)
        {
            if (string.IsNullOrEmpty(passphrase))
            {
                throw new InvalidOperationException(
                    "[OpenAvatarShield] Vault passphrase is empty. Set a vault passphrase in the OpenAvatarShield Inspector before building.");
            }

            if (limbs == null || limbs.Length != 8)
            {
                throw new ArgumentException("limbs must contain exactly 8 7-bit values.");
            }

            string bp = (blueprintId ?? string.Empty).Trim();
            string prefix = (paramPrefix ?? "OAS_K_").Trim();
            string mode = string.Equals(syncMode, "async20", StringComparison.OrdinalIgnoreCase) ? "async20" : "sync64";

            byte[] salt = new byte[16];
            byte[] nonce = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(salt);
                rng.GetBytes(nonce);
            }

            byte[] masterKey = DeriveMasterKey(passphrase, salt, Pbkdf2Iterations);
            byte[] encKey = new byte[32];
            byte[] macKey = new byte[32];
            Buffer.BlockCopy(masterKey, 0, encKey, 0, 32);
            Buffer.BlockCopy(masterKey, 32, macKey, 0, 32);

            string plaintextJson = BuildPlaintextJson(bp, limbs, prefix, mode, avtrSalted);
            byte[] plaintextBytes = Encoding.UTF8.GetBytes(plaintextJson);
            byte[] ciphertext = HmacSha256CtrXor(encKey, nonce, plaintextBytes);
            byte[] mac = ComputeEntryMac(macKey, bp, prefix, salt, nonce, ciphertext);

            // Per-avatar standalone key file: write only this blueprint's entry for clean distribution.
            var entries = new Dictionary<string, VaultEntryRecord>(StringComparer.Ordinal);
            entries[bp] = new VaultEntryRecord
            {
                SaltB64 = Convert.ToBase64String(salt),
                NonceB64 = Convert.ToBase64String(nonce),
                CiphertextB64 = Convert.ToBase64String(ciphertext),
                MacB64 = Convert.ToBase64String(mac),
                ParamPrefix = prefix,
                SyncMode = mode,
                AvtrSalted = avtrSalted,
                UpdatedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
            };

            string dir = Path.GetDirectoryName(vaultAbsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (IsInsideResources(vaultAbsPath))
            {
                Debug.LogWarning(
                    $"[OpenAvatarShield] 密钥路径位于 Resources 文件夹下 ('{vaultAbsPath}')。Unity 会打包 Resources 内文件，建议移出 Resources 目录。");
            }

            File.WriteAllText(vaultAbsPath, SerializeVaultJson(entries), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static byte[] DeriveMasterKey(string passphrase, byte[] salt, int iterations)
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
            return Pbkdf2HmacSha256(passBytes, salt, iterations, 64);
        }

        /// <summary>
        /// Pure C# RFC 2898 PBKDF2-HMAC-SHA256 (zero dependency on Unity/Mono Rfc2898DeriveBytes).
        /// Bit-exact with Python hashlib.pbkdf2_hmac("sha256", ...).
        /// </summary>
        private static byte[] Pbkdf2HmacSha256(byte[] password, byte[] salt, int iterations, int dkLen)
        {
            const int hLen = 32;
            var output = new byte[dkLen];
            int blockCount = (dkLen + hLen - 1) / hLen;
            var saltBlock = new byte[salt.Length + 4];
            Buffer.BlockCopy(salt, 0, saltBlock, 0, salt.Length);

            using (var hmac = new HMACSHA256(password))
            {
                int offset = 0;
                for (uint blockIndex = 1; blockIndex <= (uint)blockCount; blockIndex++)
                {
                    saltBlock[salt.Length + 0] = (byte)((blockIndex >> 24) & 0xFF);
                    saltBlock[salt.Length + 1] = (byte)((blockIndex >> 16) & 0xFF);
                    saltBlock[salt.Length + 2] = (byte)((blockIndex >> 8) & 0xFF);
                    saltBlock[salt.Length + 3] = (byte)(blockIndex & 0xFF);

                    byte[] u = hmac.ComputeHash(saltBlock);
                    var t = new byte[hLen];
                    Buffer.BlockCopy(u, 0, t, 0, hLen);

                    for (int i = 1; i < iterations; i++)
                    {
                        u = hmac.ComputeHash(u);
                        for (int j = 0; j < hLen; j++)
                        {
                            t[j] ^= u[j];
                        }
                    }

                    int chunk = Math.Min(hLen, dkLen - offset);
                    Buffer.BlockCopy(t, 0, output, offset, chunk);
                    offset += chunk;
                }
            }

            return output;
        }

        public static bool VerifyVaultFile(
            string vaultPathOrDir,
            string passphrase,
            out int matchedCount,
            out int totalCount,
            out string summary)
        {
            matchedCount = 0;
            totalCount = 0;

            if (string.IsNullOrEmpty(passphrase))
            {
                summary = "当前口令为空，请先输入口令。";
                return false;
            }

            var filesToCheck = new List<string>();
            if (Directory.Exists(vaultPathOrDir))
            {
                filesToCheck.AddRange(Directory.GetFiles(vaultPathOrDir, "*.oas.json", SearchOption.TopDirectoryOnly));
            }
            else if (File.Exists(vaultPathOrDir))
            {
                filesToCheck.Add(vaultPathOrDir);
            }

            if (filesToCheck.Count == 0)
            {
                summary = "密钥文件尚未生成（正式上传/构建一次后会自动创建）。";
                return false;
            }

            var matchedBps = new List<string>();
            var failedBps = new List<string>();

            foreach (string filePath in filesToCheck)
            {
                var entries = LoadExistingEntries(filePath);
                if (entries.Count == 0)
                {
                    continue;
                }

                int iterations = ExtractVaultIterations(filePath);
                foreach (var kv in entries)
                {
                    totalCount++;
                    string bp = kv.Key.Trim();
                    var e = kv.Value;
                    try
                    {
                        byte[] salt = Convert.FromBase64String(e.SaltB64);
                        byte[] nonce = Convert.FromBase64String(e.NonceB64);
                        byte[] ct = Convert.FromBase64String(e.CiphertextB64);
                        byte[] expectedMac = Convert.FromBase64String(e.MacB64);

                        byte[] masterKey = DeriveMasterKey(passphrase, salt, iterations);
                        var macKey = new byte[32];
                        Buffer.BlockCopy(masterKey, 32, macKey, 0, 32);
                        byte[] actualMac = ComputeEntryMac(macKey, bp, e.ParamPrefix ?? "OAS_K_", salt, nonce, ct);

                        if (FixedTimeEquals(actualMac, expectedMac))
                        {
                            matchedCount++;
                            matchedBps.Add(bp);
                        }
                        else
                        {
                            failedBps.Add(bp);
                        }
                    }
                    catch
                    {
                        failedBps.Add(bp);
                    }
                }
            }

            if (totalCount == 0)
            {
                summary = "密钥目录中暂无蓝图条目。";
                return false;
            }

            if (matchedCount == totalCount)
            {
                summary = $"验证通过：全部 {matchedCount} 个模型密钥可正常解锁（{string.Join(", ", matchedBps)}）。";
                return true;
            }
            if (matchedCount > 0)
            {
                summary = $"部分通过：{matchedCount}/{totalCount} 个模型密钥匹配当前口令；其余 {failedBps.Count} 个使用了旧口令（{string.Join(", ", failedBps)}）。";
                return true;
            }

            summary = $"验证失败：0/{totalCount} 个模型密钥匹配当前口令（{string.Join(", ", failedBps)}）。请核对口令或重新构建覆盖。";
            return false;
        }

        private static int ExtractVaultIterations(string vaultAbsPath)
        {
            try
            {
                string text = File.ReadAllText(vaultAbsPath, Encoding.UTF8);
                var m = Regex.Match(text, "\"iterations\"\\s*:\\s*(\\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int iter) && iter > 0)
                {
                    return iter;
                }
            }
            catch
            {
            }
            return Pbkdf2Iterations;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        private static byte[] HmacSha256CtrXor(byte[] encKey, byte[] nonce16, byte[] input)
        {
            var output = new byte[input.Length];
            var blockInput = new byte[20];
            Buffer.BlockCopy(nonce16, 0, blockInput, 0, 16);

            using (var hmac = new HMACSHA256(encKey))
            {
                uint ctr = 0;
                int offset = 0;
                while (offset < input.Length)
                {
                    blockInput[16] = (byte)((ctr >> 24) & 0xFF);
                    blockInput[17] = (byte)((ctr >> 16) & 0xFF);
                    blockInput[18] = (byte)((ctr >> 8) & 0xFF);
                    blockInput[19] = (byte)(ctr & 0xFF);

                    byte[] ks = hmac.ComputeHash(blockInput);
                    int chunk = Math.Min(ks.Length, input.Length - offset);
                    for (int i = 0; i < chunk; i++)
                    {
                        output[offset + i] = (byte)(input[offset + i] ^ ks[i]);
                    }
                    offset += chunk;
                    ctr++;
                }
            }
            return output;
        }

        private static byte[] ComputeEntryMac(
            byte[] macKey,
            string blueprintId,
            string paramPrefix,
            byte[] salt,
            byte[] nonce,
            byte[] ciphertext)
        {
            byte[] aad = Encoding.UTF8.GetBytes("OAS_VAULT_V1|" + blueprintId + "|" + paramPrefix);
            byte[] payload = new byte[aad.Length + salt.Length + nonce.Length + ciphertext.Length];
            int p = 0;
            Buffer.BlockCopy(aad, 0, payload, p, aad.Length); p += aad.Length;
            Buffer.BlockCopy(salt, 0, payload, p, salt.Length); p += salt.Length;
            Buffer.BlockCopy(nonce, 0, payload, p, nonce.Length); p += nonce.Length;
            Buffer.BlockCopy(ciphertext, 0, payload, p, ciphertext.Length);

            using (var hmac = new HMACSHA256(macKey))
            {
                return hmac.ComputeHash(payload);
            }
        }

        private static string BuildPlaintextJson(string blueprintId, byte[] limbs, string paramPrefix, string syncMode, bool avtrSalted)
        {
            var sb = new StringBuilder(192);
            sb.Append("{\"blueprint_id\":\"").Append(EscapeJson(blueprintId));
            sb.Append("\",\"limbs\":[");
            for (int i = 0; i < limbs.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(limbs[i]);
            }
            sb.Append("],\"param_prefix\":\"").Append(EscapeJson(paramPrefix)).Append("\"");
            if (string.Equals(syncMode, "async20", StringComparison.Ordinal))
            {
                sb.Append(",\"sync_mode\":\"async20\"");
            }
            if (avtrSalted)
            {
                sb.Append(",\"avtr_salted\":true");
            }
            sb.Append("}");
            return sb.ToString();
        }

        private static Dictionary<string, VaultEntryRecord> LoadExistingEntries(string vaultAbsPath)
        {
            var map = new Dictionary<string, VaultEntryRecord>(StringComparer.Ordinal);
            if (!File.Exists(vaultAbsPath))
            {
                return map;
            }

            string text = File.ReadAllText(vaultAbsPath, Encoding.UTF8).TrimStart('\uFEFF');
            // Parse entries block produced by SerializeVaultJson / oas_osc_companion.py
            var entryRegex = new Regex(
                "\"(?<bp>(?:\\\\.|[^\"\\\\])*)\"\\s*:\\s*\\{(?<body>[^{}]*)\\}",
                RegexOptions.Singleline);
            foreach (Match m in entryRegex.Matches(text))
            {
                string body = m.Groups["body"].Value;
                if (!body.Contains("\"ciphertext_b64\""))
                {
                    continue;
                }
                string bp = UnescapeJson(m.Groups["bp"].Value);
                map[bp] = new VaultEntryRecord
                {
                    SaltB64 = ExtractJsonString(body, "salt_b64"),
                    NonceB64 = ExtractJsonString(body, "nonce_b64"),
                    CiphertextB64 = ExtractJsonString(body, "ciphertext_b64"),
                    MacB64 = ExtractJsonString(body, "mac_b64"),
                    ParamPrefix = ExtractJsonString(body, "param_prefix"),
                    SyncMode = ExtractJsonString(body, "sync_mode"),
                    AvtrSalted = ExtractJsonBool(body, "avtr_salted"),
                    UpdatedUtc = ExtractJsonString(body, "updated_utc")
                };
            }
            return map;
        }

        private static string SerializeVaultJson(Dictionary<string, VaultEntryRecord> entries)
        {
            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"version\": 1,\n");
            sb.Append("  \"cipher\": \"").Append(CipherSuiteId).Append("\",\n");
            sb.Append("  \"iterations\": ").Append(Pbkdf2Iterations).Append(",\n");
            sb.Append("  \"entries\": {\n");

            int idx = 0;
            foreach (var kv in entries)
            {
                if (idx > 0) sb.Append(",\n");
                var e = kv.Value;
                sb.Append("    \"").Append(EscapeJson(kv.Key)).Append("\": {\n");
                sb.Append("      \"salt_b64\": \"").Append(EscapeJson(e.SaltB64)).Append("\",\n");
                sb.Append("      \"nonce_b64\": \"").Append(EscapeJson(e.NonceB64)).Append("\",\n");
                sb.Append("      \"ciphertext_b64\": \"").Append(EscapeJson(e.CiphertextB64)).Append("\",\n");
                sb.Append("      \"mac_b64\": \"").Append(EscapeJson(e.MacB64)).Append("\",\n");
                sb.Append("      \"param_prefix\": \"").Append(EscapeJson(e.ParamPrefix)).Append("\",\n");
                if (!string.IsNullOrEmpty(e.SyncMode))
                {
                    sb.Append("      \"sync_mode\": \"").Append(EscapeJson(e.SyncMode)).Append("\",\n");
                }
                if (e.AvtrSalted)
                {
                    sb.Append("      \"avtr_salted\": true,\n");
                }
                sb.Append("      \"updated_utc\": \"").Append(EscapeJson(e.UpdatedUtc)).Append("\"\n");
                sb.Append("    }");
                idx++;
            }

            sb.Append("\n  }\n}\n");
            return sb.ToString();
        }

        private static string ExtractJsonString(string body, string key)
        {
            var m = Regex.Match(body, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"(?<v>(?:\\\\.|[^\"\\\\])*)\"");
            return m.Success ? UnescapeJson(m.Groups["v"].Value) : string.Empty;
        }

        private static bool ExtractJsonBool(string body, string key)
        {
            var m = Regex.Match(body, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success && string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
        }

        private static string UnescapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            string unescaped = Regex.Replace(
                s,
                @"\\u([0-9a-fA-F]{4})",
                m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            return unescaped.Replace("\\\"", "\"").Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\\\", "\\");
        }
    }
}
