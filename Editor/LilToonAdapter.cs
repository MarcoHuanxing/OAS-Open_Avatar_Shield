using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Zero-material-loss companion adapter for stock lilToon shaders (jp.lilxyzw.liltoon / Assets/lilToon).
    /// Generates clean companion .shader wrappers under Assets/OpenAvatarShield_Generated/lilToon/
    /// using lilToon's official custom shader macros (LIL_CUSTOM_PROPERTIES, LIL_REQUIRE_APP_TEXCOORD3/4,
    /// LIL_CUSTOM_VERTEX_OS) while preserving 100% of lilToon's properties and lilToonInspector UI.
    /// Zero compile errors in projects where lilToon is not installed!
    /// </summary>
    internal static class LilToonAdapter
    {
        public const string GeneratedRootAssetDir = "Assets/OpenAvatarShield_Generated/lilToon";
        public const string GeneratorVersionMarker = "OAS_LILTOON_GEN_V3";

        internal sealed class VariantSpec
        {
            public string StockShaderName;
            public string ShortKey;
            public bool IsPrimaryVisible;
        }

        internal static readonly VariantSpec[] SupportedVariants =
        {
            new VariantSpec { StockShaderName = "lilToon",                              ShortKey = "Opaque",                   IsPrimaryVisible = true  },
            new VariantSpec { StockShaderName = "Hidden/lilToonCutout",                 ShortKey = "Cutout",                   IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonTransparent",            ShortKey = "Transparent",              IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonOnePassTransparent",     ShortKey = "OnePassTransparent",       IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonTwoPassTransparent",     ShortKey = "TwoPassTransparent",       IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonOutline",                ShortKey = "Outline",                  IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonCutoutOutline",          ShortKey = "CutoutOutline",            IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonTransparentOutline",     ShortKey = "TransparentOutline",       IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonOnePassTransparentOutline", ShortKey = "OnePassTransparentOutline", IsPrimaryVisible = false },
            new VariantSpec { StockShaderName = "Hidden/lilToonTwoPassTransparentOutline", ShortKey = "TwoPassTransparentOutline", IsPrimaryVisible = false },
        };

        private static readonly Dictionary<string, VariantSpec> VariantByStockName = BuildLookup();

        private static Dictionary<string, VariantSpec> BuildLookup()
        {
            var dict = new Dictionary<string, VariantSpec>(StringComparer.Ordinal);
            foreach (var v in SupportedVariants)
            {
                dict[v.StockShaderName] = v;
            }
            return dict;
        }

        public static bool IsLilToonInstalled()
        {
            return Shader.Find("lilToon") != null;
        }

        public static bool HasGeneratedCompanionShader(ShieldMode mode)
        {
            if (!TryGetMappedShaderName("lilToon", mode, out string mappedName))
            {
                return false;
            }
            Shader sh = Shader.Find(mappedName);
            if (sh == null)
            {
                return false;
            }
            string requiredProp = MeshScramblePass.GetRequiredPropertyName(mode);
            if (sh.FindPropertyIndex(requiredProp) < 0)
            {
                return false;
            }

            string modeFolder = mode == ShieldMode.OscDualSymmetric ? "OSC" : "Offline";
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string dirAbs = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, modeFolder));
            string[] candidates =
            {
                Path.Combine(dirAbs, $"OAS_lilToon_{modeFolder}_Opaque.lilcontainer"),
                Path.Combine(dirAbs, $"OAS_lilToon_{modeFolder}_Opaque.shader")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!File.Exists(candidates[i])) continue;
                try
                {
                    string text = File.ReadAllText(candidates[i], Encoding.UTF8);
                    if (text.Contains(GeneratorVersionMarker))
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }

            return false;
        }

        public static bool HasOutdatedCompanionShader(ShieldMode mode)
        {
            return TryGetMappedShaderName("lilToon", mode, out string mappedName)
                && Shader.Find(mappedName) != null
                && !HasGeneratedCompanionShader(mode);
        }

        internal static bool IsLilContainerSource(string assetPath, string src)
        {
            if (!string.IsNullOrEmpty(assetPath) &&
                (assetPath.EndsWith(".lilcontainer", StringComparison.OrdinalIgnoreCase) ||
                 assetPath.EndsWith(".lilinternal", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            if (string.IsNullOrEmpty(src))
            {
                return false;
            }
            return src.Contains("lilProperties")
                || src.Contains("lilSubShaderBRP")
                || src.Contains("lilPassShaderName");
        }

        internal static string SanitizePassShaderKey(string stockPassShaderName)
        {
            string s = (stockPassShaderName ?? "Pass").Trim();
            if (s.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring("Hidden/".Length);
            }
            return Regex.Replace(s, @"[^A-Za-z0-9_]+", "_").Trim('_');
        }

        internal static string GetMappedPassShaderName(string stockPassShaderName, ShieldMode mode)
        {
            string modeTag = mode == ShieldMode.OscDualSymmetric ? "OSC" : "Offline";
            return $"Hidden/OpenAvatarShield/lilToon/{modeTag}/Pass/{SanitizePassShaderKey(stockPassShaderName)}";
        }

        internal static List<string> ExtractUsePassShaderNames(string shaderSource)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(shaderSource))
            {
                return result;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rxUsePass = new Regex(@"UsePass\s+""([^""]+)/([^""/]+)""", RegexOptions.IgnoreCase);
            foreach (Match m in rxUsePass.Matches(shaderSource))
            {
                string targetShader = m.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(targetShader) && seen.Add(targetShader))
                {
                    result.Add(targetShader);
                }
            }
            var rxLilPass = new Regex(@"lilPassShaderName\s+""([^""]+)""", RegexOptions.IgnoreCase);
            foreach (Match m in rxLilPass.Matches(shaderSource))
            {
                string targetShader = m.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(targetShader) && seen.Add(targetShader))
                {
                    result.Add(targetShader);
                }
            }
            return result;
        }

        public static bool IsStockLilToonShader(Shader shader)
        {
            return shader != null && VariantByStockName.ContainsKey(shader.name);
        }

        public static bool TryGetMappedShaderName(string stockShaderName, ShieldMode mode, out string mappedName)
        {
            if (string.IsNullOrEmpty(stockShaderName) || !VariantByStockName.TryGetValue(stockShaderName, out var spec))
            {
                mappedName = null;
                return false;
            }

            if (spec.IsPrimaryVisible)
            {
                mappedName = mode == ShieldMode.OscDualSymmetric
                    ? "OpenAvatarShield/lilToon (OSC XTEA)"
                    : "OpenAvatarShield/lilToon (Offline LUT)";
            }
            else
            {
                string modeTag = mode == ShieldMode.OscDualSymmetric ? "OSC" : "Offline";
                mappedName = $"Hidden/OpenAvatarShield/lilToon/{modeTag}/{spec.ShortKey}";
            }
            return true;
        }

        public static Shader TryResolveCompanionShader(Shader stockShader, ShieldMode mode, bool allowGenerate = false)
        {
            if (stockShader == null || !TryGetMappedShaderName(stockShader.name, mode, out string mappedName))
            {
                return null;
            }

            Shader found = Shader.Find(mappedName);
            if (found != null)
            {
                return found;
            }

            if (allowGenerate && !Application.isPlaying && !BuildPipeline.isBuildingPlayer)
            {
                EnsureCompanionShadersGenerated(mode, forceRegenerate: false);
                return Shader.Find(mappedName);
            }

            return null;
        }

        public static int EnsureCompanionShadersGenerated(ShieldMode mode, bool forceRegenerate = false)
        {
            if (Application.isPlaying || BuildPipeline.isBuildingPlayer)
            {
                Debug.LogWarning("[OpenAvatarShield] 请在 Edit Mode（退出运行模式）下点击「生成 / 刷新 lilToon 附带着色器」。");
                return 0;
            }

            string modeFolder = mode == ShieldMode.OscDualSymmetric ? "OSC" : "Offline";
            string outAssetDir = GeneratedRootAssetDir + "/" + modeFolder;
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outAbsDir = Path.GetFullPath(Path.Combine(projectRoot, outAssetDir));
            string oasIncludePath = ResolveOasIncludePath(mode);

            // Pass 0: Clean stale generated .shader / .lilcontainer files when force-regenerating
            // so old broken V1/V2 .shader files never collide with V3 .lilcontainer files!
            if (forceRegenerate && Directory.Exists(outAbsDir))
            {
                string[] oldFiles = Directory.GetFiles(outAbsDir, "OAS_lilToon_*.*");
                for (int i = 0; i < oldFiles.Length; i++)
                {
                    string fn = Path.GetFileName(oldFiles[i]);
                    if (fn.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".lilcontainer", StringComparison.OrdinalIgnoreCase))
                    {
                        AssetDatabase.DeleteAsset(outAssetDir + "/" + fn);
                    }
                }
            }

            // Pass 1: Read stock wrapper shaders & BFS-discover all referenced UsePass / lilPassShaderName targets
            var wrapperSources = new List<(VariantSpec spec, string stockAssetPath, string stockDirUnity, string src, bool isContainer)>();
            var passQueue = new Queue<string>();
            var passVisited = new HashSet<string>(StringComparer.Ordinal);
            var passSources = new List<(string stockShaderName, string stockAssetPath, string stockDirUnity, string src, bool isContainer)>();
            var usePassTargetMap = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var spec in SupportedVariants)
            {
                if (!TryReadShaderSource(spec.StockShaderName, projectRoot, out string stockAssetPath, out string stockDirUnity, out string src))
                {
                    continue;
                }
                bool isContainer = IsLilContainerSource(stockAssetPath, src);
                wrapperSources.Add((spec, stockAssetPath, stockDirUnity, src, isContainer));
                foreach (string refTarget in ExtractUsePassShaderNames(src))
                {
                    if (passVisited.Add(refTarget))
                    {
                        passQueue.Enqueue(refTarget);
                    }
                }
            }

            while (passQueue.Count > 0)
            {
                string stockPassName = passQueue.Dequeue();
                if (!TryReadShaderSource(stockPassName, projectRoot, out string passAssetPath, out string passDirUnity, out string passSrc))
                {
                    continue;
                }
                bool isContainer = IsLilContainerSource(passAssetPath, passSrc);
                usePassTargetMap[stockPassName] = GetMappedPassShaderName(stockPassName, mode);
                passSources.Add((stockPassName, passAssetPath, passDirUnity, passSrc, isContainer));

                foreach (string nestedTarget in ExtractUsePassShaderNames(passSrc))
                {
                    if (passVisited.Add(nestedTarget))
                    {
                        passQueue.Enqueue(nestedTarget);
                    }
                }
            }

            int written = 0;
            var passImportedPaths = new List<string>();
            var wrapperImportedPaths = new List<string>();
            Directory.CreateDirectory(outAbsDir);

            // Pass 2: Write companion Pass-Provider files FIRST (the real HLSLPROGRAM passes!)
            foreach (var item in passSources)
            {
                string targetPassShaderName = usePassTargetMap[item.stockShaderName];
                string safeKey = SanitizePassShaderKey(item.stockShaderName);
                string ext = item.isContainer ? ".lilcontainer" : ".shader";
                string fileName = $"OAS_lilToon_{modeFolder}_Pass_{safeKey}{ext}";
                string targetAssetPath = outAssetDir + "/" + fileName;
                string targetAbsPath = Path.Combine(outAbsDir, fileName);

                if (!forceRegenerate && File.Exists(targetAbsPath) && Shader.Find(targetPassShaderName) != null)
                {
                    string existing = File.ReadAllText(targetAbsPath, Encoding.UTF8);
                    if (existing.Contains(GeneratorVersionMarker))
                    {
                        continue;
                    }
                }

                string generated = TransformLilToonShaderSource(
                    item.src,
                    item.stockDirUnity,
                    targetPassShaderName,
                    mode,
                    oasIncludePath,
                    usePassTargetMap,
                    item.isContainer);

                File.WriteAllText(targetAbsPath, generated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                passImportedPaths.Add(targetAssetPath);
                written++;
            }

            // Pass 3: Write wrapper files with UsePass / lilPassShaderName redirected to our companion Pass-Providers
            foreach (var item in wrapperSources)
            {
                TryGetMappedShaderName(item.spec.StockShaderName, mode, out string targetShaderName);
                string ext = item.isContainer ? ".lilcontainer" : ".shader";
                string fileName = $"OAS_lilToon_{modeFolder}_{item.spec.ShortKey}{ext}";
                string targetAssetPath = outAssetDir + "/" + fileName;
                string targetAbsPath = Path.Combine(outAbsDir, fileName);

                if (!forceRegenerate && File.Exists(targetAbsPath) && Shader.Find(targetShaderName) != null)
                {
                    string existing = File.ReadAllText(targetAbsPath, Encoding.UTF8);
                    if (existing.Contains(GeneratorVersionMarker))
                    {
                        continue;
                    }
                }

                string generated = TransformLilToonShaderSource(
                    item.src,
                    item.stockDirUnity,
                    targetShaderName,
                    mode,
                    oasIncludePath,
                    usePassTargetMap,
                    item.isContainer);

                File.WriteAllText(targetAbsPath, generated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                wrapperImportedPaths.Add(targetAssetPath);
                written++;
            }

            // Pass 4: Import pass-providers FIRST, then wrappers so UsePass / lilPassShaderName resolves immediately
            if (passImportedPaths.Count > 0 || wrapperImportedPaths.Count > 0)
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                foreach (var p in passImportedPaths)
                {
                    AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
                }
                foreach (var p in wrapperImportedPaths)
                {
                    AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
                }

                string requiredProp = MeshScramblePass.GetRequiredPropertyName(mode);
                int errCount = 0;
                int missingPropCount = 0;

                var allImported = new List<string>(passImportedPaths.Count + wrapperImportedPaths.Count);
                allImported.AddRange(passImportedPaths);
                allImported.AddRange(wrapperImportedPaths);
                foreach (var p in allImported)
                {
                    Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                    if (sh != null && ShaderUtil.ShaderHasError(sh))
                    {
                        errCount++;
                        var msgs = ShaderUtil.GetShaderMessages(sh);
                        string detail = (msgs != null && msgs.Length > 0) ? msgs[0].message : "unknown shader compile error";
                        Debug.LogError($"[OpenAvatarShield] 生成的 lilToon 附带着色器编译失败 '{sh.name}' ({p}): {detail}");
                    }
                }

                foreach (var p in wrapperImportedPaths)
                {
                    Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                    if (sh == null || sh.FindPropertyIndex(requiredProp) < 0)
                    {
                        missingPropCount++;
                        Debug.LogError(
                            $"[OpenAvatarShield] 外壳着色器 '{p}' 导入后未找到属性 '{requiredProp}'（Shader={(sh != null ? sh.name : "null")}）。");
                    }
                }

                string sampleSrcPath = wrapperSources.Count > 0 ? wrapperSources[0].stockAssetPath : "unknown";
                bool sampleContainer = wrapperSources.Count > 0 && wrapperSources[0].isContainer;
                Debug.Log(
                    $"[OpenAvatarShield] lilToon V3 附带着色器生成完成（源格式: {sampleSrcPath}, lilContainer={sampleContainer}）：" +
                    $"{passImportedPaths.Count} 个 Pass + {wrapperImportedPaths.Count} 个外壳" +
                    $"（编译错误={errCount}, 缺属性={missingPropCount}）。");
            }

            return written;
        }

        private static bool TryReadShaderSource(
            string shaderName,
            string projectRoot,
            out string stockAssetPath,
            out string dirUnity,
            out string source)
        {
            stockAssetPath = null;
            dirUnity = "Packages/jp.lilxyzw.liltoon/Shader";
            source = null;
            Shader stock = Shader.Find(shaderName);
            if (stock == null)
            {
                return false;
            }
            stockAssetPath = AssetDatabase.GetAssetPath(stock);
            if (string.IsNullOrEmpty(stockAssetPath))
            {
                return false;
            }
            string stockAbsPath = ResolveUnityAssetFullPath(stockAssetPath, projectRoot);
            if (string.IsNullOrEmpty(stockAbsPath) || !File.Exists(stockAbsPath))
            {
                return false;
            }
            dirUnity = Path.GetDirectoryName(stockAssetPath)?.Replace('\\', '/') ?? dirUnity;
            source = File.ReadAllText(stockAbsPath, Encoding.UTF8);
            return true;
        }

        private static string ResolveUnityAssetFullPath(string assetPath, string projectRoot)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return null;
            }

            var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
            if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.resolvedPath))
            {
                string pkgPrefix = pkgInfo.assetPath.TrimEnd('/');
                string normalized = assetPath.Replace('\\', '/');
                if (normalized.StartsWith(pkgPrefix + "/", StringComparison.OrdinalIgnoreCase))
                {
                    string rel = normalized.Substring(pkgPrefix.Length + 1);
                    string candidate = Path.GetFullPath(Path.Combine(pkgInfo.resolvedPath, rel));
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            string combined = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
            if (File.Exists(combined))
            {
                return combined;
            }

            string direct = Path.GetFullPath(assetPath);
            return File.Exists(direct) ? direct : null;
        }

        private static string ResolveOasIncludePath(ShieldMode mode)
        {
            string fileStem = mode == ShieldMode.OscDualSymmetric ? "OpenAvatarShieldOsc" : "OpenAvatarShield";
            string fileName = fileStem + ".hlsl";
            string defaultPath = "Packages/dev.open-avatar-shield.vrc/Shaders/Include/" + fileName;

            string[] guids = AssetDatabase.FindAssets(fileStem);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!string.IsNullOrEmpty(path) && path.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return path.Replace('\\', '/');
                }
            }

            return defaultPath;
        }

        /// <summary>
        /// Pure, deterministic shader source transformer (also covered by Tests~/verify_liltoon_adapter.py).
        /// Rewrites shader header, injects OAS Properties, absolutizes relative lilToon #includes,
        /// upgrades #pragma target to 4.0 in OSC mode, and injects official lilToon custom hooks
        /// using stateless *WithParams helpers (zero CBUFFER duplication).
        /// </summary>
        internal static string TransformLilToonShaderSource(
            string src,
            string lilToonShaderDir,
            string targetShaderName,
            ShieldMode mode,
            string oasIncludePath = null,
            Dictionary<string, string> usePassTargetMap = null,
            bool isLilContainer = false)
        {
            string normalizedDir = (lilToonShaderDir ?? "Packages/jp.lilxyzw.liltoon/Shader").Replace('\\', '/').TrimEnd('/');

            // 1. Rewrite Shader "..." header
            string result = Regex.Replace(
                src,
                @"Shader\s+""[^""]+""",
                $"Shader \"{targetShaderName}\"",
                RegexOptions.None);

            // 2. Inject OAS ShaderLab properties right after Properties block opening
            string propsBlock = mode == ShieldMode.OscDualSymmetric
                ? "\n        // OpenAvatarShield (OSC XTEA 56-bit)\n" +
                  "        _OasKey0 (\"OAS Key Limb 0\", Range(0, 127)) = 0\n" +
                  "        _OasKey1 (\"OAS Key Limb 1\", Range(0, 127)) = 0\n" +
                  "        _OasKey2 (\"OAS Key Limb 2\", Range(0, 127)) = 0\n" +
                  "        _OasKey3 (\"OAS Key Limb 3\", Range(0, 127)) = 0\n" +
                  "        _OasKey4 (\"OAS Key Limb 4\", Range(0, 127)) = 0\n" +
                  "        _OasKey5 (\"OAS Key Limb 5\", Range(0, 127)) = 0\n" +
                  "        _OasKey6 (\"OAS Key Limb 6\", Range(0, 127)) = 0\n" +
                  "        _OasKey7 (\"OAS Key Limb 7\", Range(0, 127)) = 0\n" +
                  "        _OasSaltLo (\"OAS Public Salt Lo (24-bit)\", Float) = 0\n" +
                  "        _OasSaltHi (\"OAS Public Salt Hi (24-bit)\", Float) = 0\n" +
                  "        _OasAmplitudeScale (\"OAS Amplitude Scale\", Float) = 1.0\n"
                : "\n        // OpenAvatarShield (Offline LUT)\n" +
                  "        [NoScaleOffset] _OasPermLUT (\"OAS Permutation LUT\", 2D) = \"black\" {}\n" +
                  "        _OasKey (\"OAS 8-bit Key\", Range(0, 255)) = 0\n" +
                  "        _OasAmplitudeScale (\"OAS Amplitude Scale\", Float) = 1.0\n";

            result = Regex.Replace(
                result,
                @"(Properties\s*\{)",
                "$1" + propsBlock,
                RegexOptions.None);

            // 3. Rewrite relative #include "..." paths to point to the installed lilToon Shader directory
            result = Regex.Replace(
                result,
                @"#include\s+""([^""]+)""",
                m =>
                {
                    string inc = m.Groups[1].Value;
                    if (IsExternalOrBuiltinInclude(inc))
                    {
                        return m.Value;
                    }
                    return $"#include \"{normalizedDir}/{inc}\"";
                });

            // 3b. Redirect UsePass "Hidden/ltspass_.../PASSNAME" and lilPassShaderName "Hidden/ltspass_..."
            if (usePassTargetMap != null && usePassTargetMap.Count > 0)
            {
                result = Regex.Replace(
                    result,
                    @"UsePass\s+""([^""]+)/([^""/]+)""",
                    m =>
                    {
                        string stockTarget = m.Groups[1].Value.Trim();
                        string passName = m.Groups[2].Value;
                        if (usePassTargetMap.TryGetValue(stockTarget, out string mappedTarget))
                        {
                            return $"UsePass \"{mappedTarget}/{passName}\"";
                        }
                        return m.Value;
                    },
                    RegexOptions.IgnoreCase);

                result = Regex.Replace(
                    result,
                    @"lilPassShaderName\s+""([^""]+)""",
                    m =>
                    {
                        string stockTarget = m.Groups[1].Value.Trim();
                        if (usePassTargetMap.TryGetValue(stockTarget, out string mappedTarget))
                        {
                            return $"lilPassShaderName \"{mappedTarget}\"";
                        }
                        return m.Value;
                    },
                    RegexOptions.IgnoreCase);
            }

            // 3c. Absolutize relative .lilblock paths in lilToon 2.x .lilcontainer directives (leaving keywords intact)
            bool containerMode = isLilContainer || IsLilContainerSource(string.Empty, result);
            if (containerMode)
            {
                result = Regex.Replace(
                    result,
                    @"\b(lilProperties|lilSubShaderBRP|lilSubShaderURP|lilSubShaderHDRP|lilSubShaderInsert)\s+""([^""]+)""",
                    m =>
                    {
                        string directive = m.Groups[1].Value;
                        string arg = m.Groups[2].Value;
                        if (arg.EndsWith(".lilblock", StringComparison.OrdinalIgnoreCase) && !IsExternalOrBuiltinInclude(arg))
                        {
                            return $"{directive} \"{normalizedDir}/{arg}\"";
                        }
                        return m.Value;
                    });
            }

            // 4. Upgrade #pragma target 2.0 / 2.5 / 3.0 / 3.5 -> 4.0 in OSC XTEA mode for native uint32 bit-ops
            if (mode == ShieldMode.OscDualSymmetric)
            {
                result = Regex.Replace(
                    result,
                    @"#pragma\s+target\s+(2\.0|2\.5|3\.0|3\.5)\b",
                    "#pragma target 4.0");
            }

            // 5. Inject official lilToon hooks inside HLSLINCLUDE before lilToon's common headers
            string hookBlock = BuildLilToonHookBlock(mode, oasIncludePath);
            if (Regex.IsMatch(result, @"\bHLSLINCLUDE\b"))
            {
                result = Regex.Replace(
                    result,
                    @"(\bHLSLINCLUDE\b)",
                    "$1\n" + hookBlock,
                    RegexOptions.None);
            }
            else if (Regex.IsMatch(result, @"\bCGINCLUDE\b"))
            {
                result = Regex.Replace(
                    result,
                    @"(\bCGINCLUDE\b)",
                    "$1\n" + hookBlock,
                    RegexOptions.None);
            }
            else if (containerMode)
            {
                var anchor = Regex.Match(result, @"(SubShader\s*\{|\blilSubShader(?:BRP|URP|HDRP|Tags)\b)");
                if (anchor.Success)
                {
                    string insert = "\n    HLSLINCLUDE\n" + hookBlock + "\n    ENDHLSL\n\n    ";
                    result = result.Insert(anchor.Index, insert);
                }
            }
            else
            {
                result = Regex.Replace(
                    result,
                    @"(SubShader\s*\{)",
                    "$1\n        HLSLINCLUDE\n" + hookBlock + "\n        ENDHLSL\n",
                    RegexOptions.None);
            }

            return $"// {GeneratorVersionMarker} - Auto-generated by OpenAvatarShield LilToonAdapter. Safe to delete & regenerate.\n" + result;
        }

        private static string BuildLilToonHookBlock(ShieldMode mode, string oasIncludePath = null)
        {
            if (mode == ShieldMode.OscDualSymmetric)
            {
                string inc = string.IsNullOrEmpty(oasIncludePath)
                    ? "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShieldOsc.hlsl"
                    : oasIncludePath;
                return
                    "            // --- OpenAvatarShield lilToon Companion Hooks (OSC XTEA) ---\n" +
                    "            #pragma target 4.0\n" +
                    "            #define OAS_SKIP_UNIFORM_DECLARATIONS\n" +
                    $"            #include \"{inc}\"\n" +
                    "            #define LIL_REQUIRE_APP_NORMAL\n" +
                    "            #define LIL_REQUIRE_APP_TANGENT\n" +
                    "            #define LIL_REQUIRE_APP_TEXCOORD3\n" +
                    "            #define LIL_REQUIRE_APP_TEXCOORD4\n" +
                    "            #define LIL_CUSTOM_PROPERTIES \\\n" +
                    "                float _OasKey0; float _OasKey1; float _OasKey2; float _OasKey3; \\\n" +
                    "                float _OasKey4; float _OasKey5; float _OasKey6; float _OasKey7; \\\n" +
                    "                float _OasSaltLo; float _OasSaltHi; float _OasAmplitudeScale;\n" +
                    "            #define LIL_CUSTOM_VERTEX_OS \\\n" +
                    "                OasOscDecryptVertexWithParams(positionOS.xyz, input.normalOS, input.tangentOS, float4(input.uv3, input.uv4), _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi, _OasAmplitudeScale);\n" +
                    "            // ------------------------------------------------------------";
            }

            string offInc = string.IsNullOrEmpty(oasIncludePath)
                ? "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl"
                : oasIncludePath;
            return
                "            // --- OpenAvatarShield lilToon Companion Hooks (Offline LUT) ---\n" +
                "            #define OAS_SKIP_UNIFORM_DECLARATIONS\n" +
                $"            #include \"{offInc}\"\n" +
                "            #define LIL_REQUIRE_APP_NORMAL\n" +
                "            #define LIL_REQUIRE_APP_TANGENT\n" +
                "            #define LIL_REQUIRE_APP_TEXCOORD3\n" +
                "            #define LIL_REQUIRE_APP_TEXCOORD4\n" +
                "            #define LIL_CUSTOM_PROPERTIES \\\n" +
                "                float _OasKey; float _OasAmplitudeScale;\n" +
                "            #define LIL_CUSTOM_TEXTURES \\\n" +
                "                sampler2D _OasPermLUT;\n" +
                "            #define LIL_CUSTOM_VERTEX_OS \\\n" +
                "                OasDecryptVertexWithParams(positionOS.xyz, input.normalOS, input.tangentOS, float4(input.uv3, input.uv4), _OasPermLUT, _OasKey, _OasAmplitudeScale);\n" +
                "            // --------------------------------------------------------------";
        }

        private static bool IsExternalOrBuiltinInclude(string inc)
        {
            if (string.IsNullOrEmpty(inc))
            {
                return true;
            }
            return inc.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)
                || inc.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                || inc.StartsWith("Unity", StringComparison.OrdinalIgnoreCase)
                || inc.StartsWith("AutoLight", StringComparison.OrdinalIgnoreCase)
                || inc.StartsWith("Lighting", StringComparison.OrdinalIgnoreCase)
                || inc.StartsWith("HLSLSupport", StringComparison.OrdinalIgnoreCase)
                || inc.StartsWith("TerrainEngine", StringComparison.OrdinalIgnoreCase);
        }

        [MenuItem("Tools/OpenAvatarShield/Generate lilToon Companion Shaders (OSC XTEA)")]
        public static void MenuGenerateOsc()
        {
            if (!IsLilToonInstalled())
            {
                EditorUtility.DisplayDialog("OpenAvatarShield", "lilToon is not installed in this Unity project.", "OK");
                return;
            }
            int count = EnsureCompanionShadersGenerated(ShieldMode.OscDualSymmetric, forceRegenerate: true);
            Debug.Log($"[OpenAvatarShield] Generated {count} lilToon companion shader(s) for OSC XTEA mode under {GeneratedRootAssetDir}/OSC.");
        }

        [MenuItem("Tools/OpenAvatarShield/Generate lilToon Companion Shaders (Offline LUT)")]
        public static void MenuGenerateOffline()
        {
            if (!IsLilToonInstalled())
            {
                EditorUtility.DisplayDialog("OpenAvatarShield", "lilToon is not installed in this Unity project.", "OK");
                return;
            }
            int count = EnsureCompanionShadersGenerated(ShieldMode.OfflineLut, forceRegenerate: true);
            Debug.Log($"[OpenAvatarShield] Generated {count} lilToon companion shader(s) for Offline LUT mode under {GeneratedRootAssetDir}/Offline.");
        }

        [MenuItem("Tools/OpenAvatarShield/Clean Generated lilToon Shaders")]
        public static void MenuCleanGenerated()
        {
            if (AssetDatabase.IsValidFolder(GeneratedRootAssetDir))
            {
                AssetDatabase.DeleteAsset(GeneratedRootAssetDir);
                AssetDatabase.Refresh();
                Debug.Log($"[OpenAvatarShield] Removed {GeneratedRootAssetDir}.");
            }
        }
    }
}
