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
    /// V4 uses lilToon's official .lilcontainer custom shader architecture (matching PCSS4lilToon and
    /// lilShaderContainerImporter.cs): generates lilCustomShaderDatas.lilblock, lilCustomShaderProperties.lilblock,
    /// lilCustomShaderInsert.lilblock, custom.hlsl, custom_insert.hlsl, 3 ltspass_*.lilcontainer passes,
    /// and 10 lts*.lilcontainer wrappers under Assets/OpenAvatarShield_Generated/lilToon/{OSC|Offline}/.
    /// Zero compile errors in projects where lilToon is not installed!
    /// </summary>
    internal static class LilToonAdapter
    {
        public const string GeneratedRootAssetDir = "Assets/OpenAvatarShield_Generated/lilToon";
        public const string GeneratorVersionMarker = "OAS_LILTOON_GEN_V4";

        internal sealed class VariantSpec
        {
            public string StockShaderName;
            public string ShortKey;
            public bool IsPrimaryVisible;
            public string ContainerFileName;
            public string PropsBlock;
            public string PassName;
            public string SubShaderTags;
            public string BrpUsePass;
            public string SrpUsePass;
        }

        internal static readonly VariantSpec[] SupportedVariants =
        {
            new VariantSpec
            {
                StockShaderName = "lilToon",
                ShortKey = "Opaque",
                IsPrimaryVisible = true,
                ContainerFileName = "lts.lilcontainer",
                PropsBlock = "DefaultOpaque",
                PassName = "ltspass_opaque",
                SubShaderTags = "{\"RenderType\" = \"Opaque\" \"Queue\" = \"Geometry\"}",
                BrpUsePass = "DefaultUsePass",
                SrpUsePass = "DefaultUsePass"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonCutout",
                ShortKey = "Cutout",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_cutout.lilcontainer",
                PropsBlock = "DefaultCutout",
                PassName = "ltspass_cutout",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest\"}",
                BrpUsePass = "DefaultUsePass",
                SrpUsePass = "DefaultUsePass"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonTransparent",
                ShortKey = "Transparent",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_trans.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePass",
                SrpUsePass = "DefaultUsePass"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonOnePassTransparent",
                ShortKey = "OnePassTransparent",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_onetrans.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassNoForwardAdd",
                SrpUsePass = "DefaultUsePass"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonTwoPassTransparent",
                ShortKey = "TwoPassTransparent",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_twotrans.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassNoForwardAddTwo",
                SrpUsePass = "DefaultUsePass"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonOutline",
                ShortKey = "Outline",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_o.lilcontainer",
                PropsBlock = "DefaultOpaque",
                PassName = "ltspass_opaque",
                SubShaderTags = "{\"RenderType\" = \"Opaque\" \"Queue\" = \"Geometry\"}",
                BrpUsePass = "DefaultUsePassOutline",
                SrpUsePass = "DefaultUsePassOutline"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonCutoutOutline",
                ShortKey = "CutoutOutline",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_cutout_o.lilcontainer",
                PropsBlock = "DefaultCutout",
                PassName = "ltspass_cutout",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest\"}",
                BrpUsePass = "DefaultUsePassOutline",
                SrpUsePass = "DefaultUsePassOutline"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonTransparentOutline",
                ShortKey = "TransparentOutline",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_trans_o.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassOutline",
                SrpUsePass = "DefaultUsePassOutline"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonOnePassTransparentOutline",
                ShortKey = "OnePassTransparentOutline",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_onetrans_o.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassOutlineNoForwardAdd",
                SrpUsePass = "DefaultUsePassOutline"
            },
            new VariantSpec
            {
                StockShaderName = "Hidden/lilToonTwoPassTransparentOutline",
                ShortKey = "TwoPassTransparentOutline",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_twotrans_o.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassOutlineNoForwardAddTwo",
                SrpUsePass = "DefaultUsePassOutline"
            },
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

        public static bool HasGeneratedCompanionShader(ShieldMode mode)
        {
            if (!TryGetMappedShaderName("lilToon", mode, out string opaqueName) ||
                !TryGetMappedShaderName("Hidden/lilToonOutline", mode, out string outlineName))
            {
                return false;
            }

            Shader opaqueSh = Shader.Find(opaqueName);
            Shader outlineSh = Shader.Find(outlineName);
            if (opaqueSh == null || outlineSh == null)
            {
                return false;
            }

            string requiredProp = MeshScramblePass.GetRequiredPropertyName(mode);
            if (opaqueSh.FindPropertyIndex(requiredProp) < 0 || outlineSh.FindPropertyIndex(requiredProp) < 0)
            {
                return false;
            }

            string modeFolder = mode == ShieldMode.OscDualSymmetric ? "OSC" : "Offline";
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string customHlslPath = Path.GetFullPath(Path.Combine(
                projectRoot,
                GeneratedRootAssetDir,
                modeFolder,
                "custom.hlsl"));
            if (!File.Exists(customHlslPath))
            {
                return false;
            }
            try
            {
                return File.ReadAllText(customHlslPath, Encoding.UTF8).Contains(GeneratorVersionMarker);
            }
            catch
            {
                return false;
            }
        }

        public static bool HasOutdatedCompanionShader(ShieldMode mode)
        {
            return TryGetMappedShaderName("lilToon", mode, out string mappedName)
                && Shader.Find(mappedName) != null
                && !HasGeneratedCompanionShader(mode);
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

        /// <summary>
        /// Generates a complete official lilToon .lilcontainer custom shader suite under
        /// Assets/OpenAvatarShield_Generated/lilToon/{OSC|Offline}/, matching PCSS4lilToon's structure.
        /// </summary>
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
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

            // Clean stale generated files (old V1/V2/V3 .shader or .lilcontainer files) so zero name collisions occur
            if (forceRegenerate && Directory.Exists(outAbsDir))
            {
                string[] existingFiles = Directory.GetFiles(outAbsDir, "*.*");
                for (int i = 0; i < existingFiles.Length; i++)
                {
                    string fn = Path.GetFileName(existingFiles[i]);
                    if (fn.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".lilcontainer", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".lilblock", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase))
                    {
                        AssetDatabase.DeleteAsset(outAssetDir + "/" + fn);
                    }
                }
            }

            Directory.CreateDirectory(outAbsDir);

            // 1. Write the 5 shared official lilToon custom shader support files
            File.WriteAllText(Path.Combine(outAbsDir, "lilCustomShaderDatas.lilblock"), BuildDatasBlock(mode), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, "lilCustomShaderProperties.lilblock"), BuildPropertiesBlock(mode), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, "lilCustomShaderInsert.lilblock"), "#include \"custom_insert.hlsl\"\n", utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, "custom.hlsl"), BuildCustomHlsl(mode), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, "custom_insert.hlsl"), BuildCustomInsertHlsl(oasIncludePath), utf8NoBom);

            // 2. Write the 3 official ltspass_*.lilcontainer pass-provider files
            var passPaths = new List<string>(3);
            WritePassContainer(outAbsDir, outAssetDir, "ltspass_opaque.lilcontainer", "ltspass_opaque", 0, "Default", utf8NoBom, passPaths);
            WritePassContainer(outAbsDir, outAssetDir, "ltspass_cutout.lilcontainer", "ltspass_cutout", 1, "Default", utf8NoBom, passPaths);
            WritePassContainer(outAbsDir, outAssetDir, "ltspass_transparent.lilcontainer", "ltspass_transparent", 2, "DefaultTwoSide", utf8NoBom, passPaths);

            // 3. Write the 10 official lts*.lilcontainer wrapper files
            var wrapperPaths = new List<string>(SupportedVariants.Length);
            foreach (var spec in SupportedVariants)
            {
                TryGetMappedShaderName(spec.StockShaderName, mode, out string targetShaderName);
                string wrapperContent = BuildWrapperContainer(spec, targetShaderName);
                File.WriteAllText(Path.Combine(outAbsDir, spec.ContainerFileName), wrapperContent, utf8NoBom);
                wrapperPaths.Add(outAssetDir + "/" + spec.ContainerFileName);
            }

            // 4. Import in strict dependency order: Refresh -> Pass containers -> Wrapper containers
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            foreach (var p in passPaths)
            {
                AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh != null)
                {
                    ShaderUtil.RegisterShader(sh);
                }
            }

            foreach (var p in wrapperPaths)
            {
                AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh != null)
                {
                    ShaderUtil.RegisterShader(sh);
                }
            }

            // 5. Verify compilation and property presence immediately
            string requiredProp = MeshScramblePass.GetRequiredPropertyName(mode);
            int errCount = 0;
            int missingPropCount = 0;

            var allContainers = new List<string>(passPaths.Count + wrapperPaths.Count);
            allContainers.AddRange(passPaths);
            allContainers.AddRange(wrapperPaths);

            foreach (var p in allContainers)
            {
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh != null && ShaderUtil.ShaderHasError(sh))
                {
                    errCount++;
                    var msgs = ShaderUtil.GetShaderMessages(sh);
                    string detail = (msgs != null && msgs.Length > 0) ? msgs[0].message : "unknown shader compile error";
                    Debug.LogError($"[OpenAvatarShield] lilToon V4 附带着色器编译失败 '{sh.name}' ({p}): {detail}");
                }
            }

            foreach (var p in wrapperPaths)
            {
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh == null || sh.FindPropertyIndex(requiredProp) < 0)
                {
                    missingPropCount++;
                    Debug.LogError(
                        $"[OpenAvatarShield] 外壳容器 '{p}' 导入后未找到属性 '{requiredProp}'（Shader={(sh != null ? sh.name : "null")}）。");
                }
            }

            Debug.Log(
                $"[OpenAvatarShield] lilToon V4 (.lilcontainer) 附带着色器生成完成：{passPaths.Count} 个 Pass + " +
                $"{wrapperPaths.Count} 个外壳（编译错误={errCount}, 缺属性={missingPropCount}）。");

            return passPaths.Count + wrapperPaths.Count;
        }

        private static void WritePassContainer(
            string outAbsDir,
            string outAssetDir,
            string fileName,
            string passShaderKey,
            int lilRenderMode,
            string brpBlock,
            UTF8Encoding utf8NoBom,
            List<string> passPaths)
        {
            string content =
                $"Shader \"Hidden/*LIL_SHADER_NAME*/{passShaderKey}\"\n" +
                "{\n" +
                "    HLSLINCLUDE\n" +
                $"        #define LIL_RENDER {lilRenderMode}\n" +
                "        #include \"custom.hlsl\"\n" +
                "    ENDHLSL\n" +
                "\n" +
                "    lilSubShaderInsert \"lilCustomShaderInsert.lilblock\"\n" +
                $"    lilSubShaderBRP \"{brpBlock}\"\n" +
                "    lilSubShaderURP \"Default\"\n" +
                "    lilSubShaderHDRP \"Default\"\n" +
                "\n" +
                "    CustomEditor \"*LIL_EDITOR_NAME*\"\n" +
                "}\n";
            File.WriteAllText(Path.Combine(outAbsDir, fileName), content, utf8NoBom);
            passPaths.Add(outAssetDir + "/" + fileName);
        }

        private static string BuildWrapperContainer(VariantSpec spec, string targetShaderName)
        {
            return
                $"Shader \"{targetShaderName}\"\n" +
                "{\n" +
                "    Properties\n" +
                "    {\n" +
                "        lilProperties \"Default\"\n" +
                $"        lilProperties \"{spec.PropsBlock}\"\n" +
                "        lilProperties \"lilCustomShaderProperties.lilblock\"\n" +
                "    }\n" +
                "\n" +
                $"    lilPassShaderName \"Hidden/*LIL_SHADER_NAME*/{spec.PassName}\"\n" +
                $"    lilSubShaderTags {spec.SubShaderTags}\n" +
                $"    lilSubShaderBRP \"{spec.BrpUsePass}\"\n" +
                $"    lilSubShaderURP \"{spec.SrpUsePass}\"\n" +
                $"    lilSubShaderHDRP \"{spec.SrpUsePass}\"\n" +
                "\n" +
                "    CustomEditor \"*LIL_EDITOR_NAME*\"\n" +
                "}\n";
        }

        private static string BuildDatasBlock(ShieldMode mode)
        {
            string modeTag = mode == ShieldMode.OscDualSymmetric ? "OSC" : "Offline";
            var sb = new StringBuilder();
            sb.AppendLine($"ShaderName \"OpenAvatarShield/lilToon/{modeTag}\"");
            sb.AppendLine("EditorName \"lilToon.lilToonInspector\"");
            if (mode == ShieldMode.OscDualSymmetric)
            {
                sb.AppendLine("Replace \"#pragma target 3.5\" \"#pragma target 4.0\"");
                sb.AppendLine("Replace \"#pragma target 3.0\" \"#pragma target 4.0\"");
            }
            return sb.ToString();
        }

        private static string BuildPropertiesBlock(ShieldMode mode)
        {
            if (mode == ShieldMode.OscDualSymmetric)
            {
                return
                    $"        // {GeneratorVersionMarker} - OpenAvatarShield (OSC XTEA 56-bit)\n" +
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
                    "        _OasAmplitudeScale (\"OAS Amplitude Scale\", Float) = 1.0\n";
            }

            return
                $"        // {GeneratorVersionMarker} - OpenAvatarShield (Offline LUT)\n" +
                "        [NoScaleOffset] _OasPermLUT (\"OAS Permutation LUT\", 2D) = \"black\" {}\n" +
                "        _OasKey (\"OAS 8-bit Key\", Range(0, 255)) = 0\n" +
                "        _OasAmplitudeScale (\"OAS Amplitude Scale\", Float) = 1.0\n";
        }

        private static string BuildCustomHlsl(ShieldMode mode)
        {
            if (mode == ShieldMode.OscDualSymmetric)
            {
                return
                    $"// {GeneratorVersionMarker} - OpenAvatarShield lilToon Custom Macros (OSC XTEA)\n" +
                    "#define LIL_REQUIRE_APP_NORMAL\n" +
                    "#define LIL_REQUIRE_APP_TANGENT\n" +
                    "#define LIL_REQUIRE_APP_TEXCOORD3\n" +
                    "#define LIL_REQUIRE_APP_TEXCOORD4\n" +
                    "\n" +
                    "#define LIL_CUSTOM_PROPERTIES \\\n" +
                    "    float _OasKey0; float _OasKey1; float _OasKey2; float _OasKey3; \\\n" +
                    "    float _OasKey4; float _OasKey5; float _OasKey6; float _OasKey7; \\\n" +
                    "    float _OasSaltLo; float _OasSaltHi; float _OasAmplitudeScale;\n" +
                    "\n" +
                    "#define LIL_CUSTOM_VERTEX_OS \\\n" +
                    "    OasOscDecryptVertexWithParams(positionOS.xyz, input.normalOS, input.tangentOS, float4(input.uv3, input.uv4), _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi, _OasAmplitudeScale);\n";
            }

            return
                $"// {GeneratorVersionMarker} - OpenAvatarShield lilToon Custom Macros (Offline LUT)\n" +
                "#define LIL_REQUIRE_APP_NORMAL\n" +
                "#define LIL_REQUIRE_APP_TANGENT\n" +
                "#define LIL_REQUIRE_APP_TEXCOORD3\n" +
                "#define LIL_REQUIRE_APP_TEXCOORD4\n" +
                "\n" +
                "#define LIL_CUSTOM_PROPERTIES \\\n" +
                "    float _OasKey; float _OasAmplitudeScale;\n" +
                "\n" +
                "#define LIL_CUSTOM_TEXTURES \\\n" +
                "    sampler2D _OasPermLUT;\n" +
                "\n" +
                "#define LIL_CUSTOM_VERTEX_OS \\\n" +
                "    OasDecryptVertexWithParams(positionOS.xyz, input.normalOS, input.tangentOS, float4(input.uv3, input.uv4), _OasPermLUT, _OasKey, _OasAmplitudeScale);\n";
        }

        private static string BuildCustomInsertHlsl(string oasIncludePath)
        {
            return
                $"// {GeneratorVersionMarker} - OpenAvatarShield HLSL Include\n" +
                "#define OAS_SKIP_UNIFORM_DECLARATIONS\n" +
                $"#include \"{oasIncludePath}\"\n";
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
        /// Pure shader source transformer retained for standalone shader testing and compatibility.
        /// </summary>
        internal static string TransformLilToonShaderSource(
            string src,
            string lilToonShaderDir,
            string targetShaderName,
            ShieldMode mode,
            string oasIncludePath = null)
        {
            string normalizedDir = (lilToonShaderDir ?? "Packages/jp.lilxyzw.liltoon/Shader").Replace('\\', '/').TrimEnd('/');
            string result = Regex.Replace(src, @"Shader\s+""[^""]+""", $"Shader \"{targetShaderName}\"", RegexOptions.None);
            result = Regex.Replace(result, @"(Properties\s*\{)", "$1\n" + BuildPropertiesBlock(mode), RegexOptions.None);
            result = Regex.Replace(
                result,
                @"#include\s+""([^""]+)""",
                m => IsExternalOrBuiltinInclude(m.Groups[1].Value) ? m.Value : $"#include \"{normalizedDir}/{m.Groups[1].Value}\"");
            if (mode == ShieldMode.OscDualSymmetric)
            {
                result = Regex.Replace(result, @"#pragma\s+target\s+(2\.0|2\.5|3\.0|3\.5)\b", "#pragma target 4.0");
            }
            string inc = string.IsNullOrEmpty(oasIncludePath)
                ? (mode == ShieldMode.OscDualSymmetric
                    ? "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShieldOsc.hlsl"
                    : "Packages/dev.open-avatar-shield.vrc/Shaders/Include/OpenAvatarShield.hlsl")
                : oasIncludePath;
            string hook = BuildCustomInsertHlsl(inc) + BuildCustomHlsl(mode);
            if (Regex.IsMatch(result, @"\bHLSLINCLUDE\b"))
            {
                result = new Regex(@"(\bHLSLINCLUDE\b)").Replace(result, "$1\n" + hook, 1);
            }
            return $"// {GeneratorVersionMarker}\n" + result;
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
            Debug.Log($"[OpenAvatarShield] Generated {count} lilToon V4 companion shader(s) for OSC XTEA mode under {GeneratedRootAssetDir}/OSC.");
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
            Debug.Log($"[OpenAvatarShield] Generated {count} lilToon V4 companion shader(s) for Offline LUT mode under {GeneratedRootAssetDir}/Offline.");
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
