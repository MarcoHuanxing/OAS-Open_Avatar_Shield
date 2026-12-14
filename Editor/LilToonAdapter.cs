using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Zero-material-loss companion adapter for stock lilToon shaders (jp.lilxyzw.liltoon / Assets/lilToon).
    /// Uses lilToon's official .lilcontainer custom shader architecture: generates lilCustomShaderDatas.lilblock,
    /// lilCustomShaderProperties.lilblock, lilCustomShaderInsert.lilblock, custom.hlsl, custom_insert.hlsl,
    /// oas_fakeshadow_brp.lilblock, oas_pass_fakeshadow.hlsl, 3 ltspass_*.lilcontainer pass providers, and
    /// 16 lts*.lilcontainer wrappers (10 core + FakeShadow / OutlineOnly* / Overlay*) under
    /// Assets/OpenAvatarShield_Generated/lilToon/. Zero compile errors when lilToon is not installed.
    /// </summary>
    internal static class LilToonAdapter
    {
        public const string GeneratedRootAssetDir = "Assets/OpenAvatarShield_Generated/lilToon";
        public const string GeneratorVersionMarker = "OAS_LILTOON_GEN_1_4";

        private static readonly string[] RequiredCompanionProperties =
        {
            MeshScramblePass.OscSaltLoPropertyName,
            TextureScramblePass.TexEncryptedPropertyName,
            MaterialPatchPass.MatObfuscatedPropertyName,
            TextureScramblePass.OasMainTexPropertyName
        };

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
            public bool IsStandaloneCustomContainer;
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
            new VariantSpec
            {
                StockShaderName = "_lil/[Optional] lilToonFakeShadow",
                ShortKey = "FakeShadow",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_fakeshadow.lilcontainer",
                PropsBlock = "DefaultFakeShadow",
                PassName = null,
                SubShaderTags = "{\"RenderType\" = \"Transparent\" \"Queue\" = \"AlphaTest+55\"}",
                BrpUsePass = "oas_fakeshadow_brp.lilblock",
                SrpUsePass = "DefaultFakeShadow",
                IsStandaloneCustomContainer = true
            },
            new VariantSpec
            {
                StockShaderName = "_lil/[Optional] lilToonOutlineOnly",
                ShortKey = "OutlineOnly",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_oo.lilcontainer",
                PropsBlock = "DefaultOpaque",
                PassName = "ltspass_opaque",
                SubShaderTags = "{\"RenderType\" = \"Opaque\" \"Queue\" = \"Geometry\"}",
                BrpUsePass = "DefaultUsePassOutlineOnly",
                SrpUsePass = "DefaultUsePassOutlineOnly"
            },
            new VariantSpec
            {
                StockShaderName = "_lil/[Optional] lilToonOutlineOnlyCutout",
                ShortKey = "OutlineOnlyCutout",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_cutout_oo.lilcontainer",
                PropsBlock = "DefaultCutout",
                PassName = "ltspass_cutout",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest\"}",
                BrpUsePass = "DefaultUsePassOutlineOnly",
                SrpUsePass = "DefaultUsePassOutlineOnly"
            },
            new VariantSpec
            {
                StockShaderName = "_lil/[Optional] lilToonOutlineOnlyTransparent",
                ShortKey = "OutlineOnlyTransparent",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_trans_oo.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassOutlineOnly",
                SrpUsePass = "DefaultUsePassOutlineOnly"
            },
            new VariantSpec
            {
                StockShaderName = "_lil/[Optional] lilToonOverlay",
                ShortKey = "Overlay",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_overlay.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassOverlay",
                SrpUsePass = "DefaultUsePassOverlay"
            },
            new VariantSpec
            {
                StockShaderName = "_lil/[Optional] lilToonOverlayOnePass",
                ShortKey = "OverlayOnePass",
                IsPrimaryVisible = false,
                ContainerFileName = "lts_overlay_one.lilcontainer",
                PropsBlock = "DefaultTransparent",
                PassName = "ltspass_transparent",
                SubShaderTags = "{\"RenderType\" = \"TransparentCutout\" \"Queue\" = \"AlphaTest+10\"}",
                BrpUsePass = "DefaultUsePassOverlayNoForwardAdd",
                SrpUsePass = "DefaultUsePassOverlay"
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

        public static bool TryGetMappedShaderName(string stockShaderName, out string mappedName)
        {
            if (string.IsNullOrEmpty(stockShaderName) || !VariantByStockName.TryGetValue(stockShaderName, out var spec))
            {
                mappedName = null;
                return false;
            }

            mappedName = spec.IsPrimaryVisible
                ? "OpenAvatarShield/lilToon"
                : $"Hidden/OpenAvatarShield/lilToon/{spec.ShortKey}";
            return true;
        }

        internal static string GetContainerAssetPath(string fileName)
        {
            return $"{GeneratedRootAssetDir}/{fileName}";
        }

        private static bool TryReadShaderSourceSubAsset(string assetPath, out string sourceText)
        {
            sourceText = null;
            if (string.IsNullOrEmpty(assetPath) || !assetPath.EndsWith(".lilcontainer", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            var subAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            if (subAssets == null)
            {
                return false;
            }
            for (int i = 0; i < subAssets.Length; i++)
            {
                if (subAssets[i] is TextAsset ta && string.Equals(ta.name, "Shader Source", StringComparison.Ordinal))
                {
                    sourceText = ta.text ?? string.Empty;
                    return true;
                }
            }
            return false;
        }

        public static bool HasGeneratedCompanionShader()
        {
            string passOpaquePath = GetContainerAssetPath("ltspass_opaque.lilcontainer");
            string fakeShadowPath = GetContainerAssetPath("lts_fakeshadow.lilcontainer");
            Shader opaqueSh = AssetDatabase.LoadAssetAtPath<Shader>(GetContainerAssetPath("lts.lilcontainer"));
            Shader outlineSh = AssetDatabase.LoadAssetAtPath<Shader>(GetContainerAssetPath("lts_o.lilcontainer"));
            Shader passOpaqueSh = AssetDatabase.LoadAssetAtPath<Shader>(passOpaquePath);
            Shader fakeShadowSh = AssetDatabase.LoadAssetAtPath<Shader>(fakeShadowPath);
            if (opaqueSh == null || outlineSh == null || passOpaqueSh == null || fakeShadowSh == null)
            {
                return false;
            }

            if (ShaderUtil.ShaderHasError(opaqueSh) ||
                ShaderUtil.ShaderHasError(outlineSh) ||
                ShaderUtil.ShaderHasError(passOpaqueSh) ||
                ShaderUtil.ShaderHasError(fakeShadowSh))
            {
                return false;
            }

            for (int i = 0; i < RequiredCompanionProperties.Length; i++)
            {
                string prop = RequiredCompanionProperties[i];
                if (opaqueSh.FindPropertyIndex(prop) < 0 ||
                    outlineSh.FindPropertyIndex(prop) < 0 ||
                    fakeShadowSh.FindPropertyIndex(prop) < 0)
                {
                    return false;
                }
            }

            if (TryReadShaderSourceSubAsset(passOpaquePath, out string passSource) &&
                (!passSource.Contains("custom.hlsl") || !passSource.Contains("custom_insert.hlsl")))
            {
                return false;
            }

            if (TryReadShaderSourceSubAsset(fakeShadowPath, out string fsSource) &&
                (!fsSource.Contains("oas_pass_fakeshadow.hlsl") || !fsSource.Contains("custom.hlsl") || !fsSource.Contains("custom_insert.hlsl")))
            {
                return false;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string customHlslPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "custom.hlsl"));
            string customInsertPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "custom_insert.hlsl"));
            string fsBlockPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "oas_fakeshadow_brp.lilblock"));
            string fsPassPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "oas_pass_fakeshadow.hlsl"));
            if (!File.Exists(customHlslPath) || !File.Exists(customInsertPath) || !File.Exists(fsBlockPath) || !File.Exists(fsPassPath))
            {
                return false;
            }
            try
            {
                string customHlsl = File.ReadAllText(customHlslPath, Encoding.UTF8);
                string customInsert = File.ReadAllText(customInsertPath, Encoding.UTF8);
                string fsPass = File.ReadAllText(fsPassPath, Encoding.UTF8);
                return customHlsl.Contains(GeneratorVersionMarker)
                    && customHlsl.Contains("OasOscDecryptVertexWithParams")
                    && customHlsl.Contains("OVERRIDE_MAIN")
                    && customHlsl.Contains("_OasMainTex")
                    && customInsert.Contains(GeneratorVersionMarker)
                    && customInsert.Contains("OpenAvatarShieldOsc.hlsl")
                    && customInsert.Contains("OpenAvatarShieldTex.hlsl")
                    && fsPass.Contains(GeneratorVersionMarker)
                    && fsPass.Contains("OasOscDecryptVertexWithParams");
            }
            catch
            {
                return false;
            }
        }

        public static string GetCompanionHealthSummary()
        {
            string requiredProp = MeshScramblePass.OscSaltLoPropertyName;
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outlineContainerPath = GetContainerAssetPath("lts_o.lilcontainer");
            string outlineAbsPath = Path.GetFullPath(Path.Combine(projectRoot, outlineContainerPath));
            if (!File.Exists(outlineAbsPath))
            {
                return $"尚未生成附带着色器容器 '{outlineContainerPath}'";
            }

            string passOpaquePath = GetContainerAssetPath("ltspass_opaque.lilcontainer");
            Shader passOpaqueSh = AssetDatabase.LoadAssetAtPath<Shader>(passOpaquePath);
            if (passOpaqueSh == null)
            {
                var mainObj = AssetDatabase.LoadMainAssetAtPath(passOpaquePath);
                string typeName = mainObj != null ? mainObj.GetType().FullName : "null";
                return $"Pass 容器 ltspass_opaque.lilcontainer 未导入为 Shader（MainAsset={typeName}，请检查 lilToon 的 lilShaderContainerImporter 是否启用）";
            }
            if (ShaderUtil.ShaderHasError(passOpaqueSh))
            {
                return $"Pass 容器 ltspass_opaque.lilcontainer 编译失败：{DescribeShaderDiagnostics(passOpaqueSh, requiredProp)}";
            }
            if (TryReadShaderSourceSubAsset(passOpaquePath, out string passSource) &&
                (!passSource.Contains("custom.hlsl") || !passSource.Contains("custom_insert.hlsl")))
            {
                return "Pass 容器源码缺少 custom.hlsl / custom_insert.hlsl 引用，请重新点击生成。";
            }

            Shader opaqueSh = AssetDatabase.LoadAssetAtPath<Shader>(GetContainerAssetPath("lts.lilcontainer"));
            Shader outlineSh = AssetDatabase.LoadAssetAtPath<Shader>(outlineContainerPath);
            string fakeShadowPath = GetContainerAssetPath("lts_fakeshadow.lilcontainer");
            Shader fakeShadowSh = AssetDatabase.LoadAssetAtPath<Shader>(fakeShadowPath);
            if (opaqueSh == null || outlineSh == null)
            {
                var mainObj = AssetDatabase.LoadMainAssetAtPath(outlineContainerPath);
                string typeName = mainObj != null ? mainObj.GetType().FullName : "null";
                return $"外壳容器 '{outlineContainerPath}' 未导入为 Shader（MainAsset={typeName}）";
            }
            if (fakeShadowSh == null)
            {
                return $"FakeShadow 容器 '{fakeShadowPath}' 缺失或未导入为 Shader（期望 {GeneratorVersionMarker}，请重新点击生成）";
            }
            if (ShaderUtil.ShaderHasError(opaqueSh))
            {
                return $"外壳容器 lts.lilcontainer 编译失败：{DescribeShaderDiagnostics(opaqueSh, requiredProp)}";
            }
            if (ShaderUtil.ShaderHasError(outlineSh))
            {
                return $"外壳容器 lts_o.lilcontainer 编译失败：{DescribeShaderDiagnostics(outlineSh, requiredProp)}";
            }
            if (ShaderUtil.ShaderHasError(fakeShadowSh))
            {
                return $"FakeShadow 容器 lts_fakeshadow.lilcontainer 编译失败：{DescribeShaderDiagnostics(fakeShadowSh, requiredProp)}";
            }
            if (TryReadShaderSourceSubAsset(fakeShadowPath, out string fsSource) &&
                (!fsSource.Contains("oas_pass_fakeshadow.hlsl") || !fsSource.Contains("custom.hlsl") || !fsSource.Contains("custom_insert.hlsl")))
            {
                return "FakeShadow 容器源码缺少 oas_pass_fakeshadow.hlsl / custom.hlsl / custom_insert.hlsl 引用，请重新点击生成。";
            }
            for (int i = 0; i < RequiredCompanionProperties.Length; i++)
            {
                string prop = RequiredCompanionProperties[i];
                if (opaqueSh.FindPropertyIndex(prop) < 0 || outlineSh.FindPropertyIndex(prop) < 0 || fakeShadowSh.FindPropertyIndex(prop) < 0)
                {
                    return $"外壳容器缺少属性 '{prop}'：{DescribeShaderDiagnostics(outlineSh, prop)}";
                }
            }

            string customHlslPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "custom.hlsl"));
            if (!File.Exists(customHlslPath))
            {
                return $"custom.hlsl 缺失（期望 {GeneratorVersionMarker}）";
            }
            string customHlslText = File.ReadAllText(customHlslPath, Encoding.UTF8);
            if (!customHlslText.Contains(GeneratorVersionMarker) ||
                !customHlslText.Contains("OasOscDecryptVertexWithParams") ||
                !customHlslText.Contains("OVERRIDE_MAIN") ||
                !customHlslText.Contains("_OasMainTex"))
            {
                return $"custom.hlsl 版本不匹配或缺少加密解密宏（期望 {GeneratorVersionMarker}，请重新点击生成）";
            }

            string customInsertPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "custom_insert.hlsl"));
            if (!File.Exists(customInsertPath))
            {
                return $"custom_insert.hlsl 缺失（期望 {GeneratorVersionMarker}）";
            }
            string customInsertText = File.ReadAllText(customInsertPath, Encoding.UTF8);
            if (!customInsertText.Contains(GeneratorVersionMarker) ||
                !customInsertText.Contains("OpenAvatarShieldOsc.hlsl") ||
                !customInsertText.Contains("OpenAvatarShieldTex.hlsl"))
            {
                return $"custom_insert.hlsl 版本不匹配或缺少头文件引用（期望 {GeneratorVersionMarker}，请重新点击生成）";
            }

            string fsBlockPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "oas_fakeshadow_brp.lilblock"));
            string fsPassPath = Path.GetFullPath(Path.Combine(projectRoot, GeneratedRootAssetDir, "oas_pass_fakeshadow.hlsl"));
            if (!File.Exists(fsBlockPath) || !File.Exists(fsPassPath))
            {
                return $"FakeShadow 支持文件缺失（期望 {GeneratorVersionMarker}，请重新点击生成）";
            }
            string fsPassText = File.ReadAllText(fsPassPath, Encoding.UTF8);
            if (!fsPassText.Contains(GeneratorVersionMarker) || !fsPassText.Contains("OasOscDecryptVertexWithParams"))
            {
                return $"oas_pass_fakeshadow.hlsl 版本不匹配或缺少解密调用（期望 {GeneratorVersionMarker}，请重新点击生成）";
            }

            return "lilToon 附带着色器已就绪";
        }

        public static string DescribeShaderDiagnostics(Shader sh, string requiredProp)
        {
            if (sh == null)
            {
                return "shader=null";
            }

            string assetPath = AssetDatabase.GetAssetPath(sh);
            string mainType = "null";
            if (!string.IsNullOrEmpty(assetPath))
            {
                var mainObj = AssetDatabase.LoadMainAssetAtPath(assetPath);
                if (mainObj != null)
                {
                    mainType = mainObj.GetType().Name;
                }
            }

            int propCount = sh.GetPropertyCount();
            int propIdx = string.IsNullOrEmpty(requiredProp) ? -1 : sh.FindPropertyIndex(requiredProp);
            bool hasError = ShaderUtil.ShaderHasError(sh);
            string firstMsg = "none";
            var msgs = ShaderUtil.GetShaderMessages(sh);
            if (msgs != null && msgs.Length > 0)
            {
                var chosen = msgs[0];
                for (int i = 0; i < msgs.Length; i++)
                {
                    if (msgs[i].severity.ToString().IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        chosen = msgs[i];
                        break;
                    }
                }
                firstMsg = $"{chosen.severity}:{chosen.message} ({chosen.file}:{chosen.line})";
            }

            string sourceInfo = string.Empty;
            if (TryReadShaderSourceSubAsset(assetPath, out string txt))
            {
                bool sourceHasProp = !string.IsNullOrEmpty(requiredProp) && txt.Contains(requiredProp);
                sourceInfo = $", hasSourceSubAsset=True, sourceHasProp={sourceHasProp}, sourceLen={txt.Length}";
            }

            return $"assetPath='{assetPath}', mainAssetType={mainType}, propCount={propCount}, propIdx={propIdx}, hasError={hasError}, msg='{firstMsg}'{sourceInfo}";
        }

        public static Shader TryResolveCompanionShader(Shader stockShader, bool allowGenerate = false)
        {
            if (stockShader == null || !VariantByStockName.TryGetValue(stockShader.name, out var spec))
            {
                return null;
            }

            string containerPath = GetContainerAssetPath(spec.ContainerFileName);
            Shader direct = AssetDatabase.LoadAssetAtPath<Shader>(containerPath);
            if (direct != null)
            {
                return direct;
            }

            if (TryGetMappedShaderName(stockShader.name, out string mappedName))
            {
                Shader found = Shader.Find(mappedName);
                if (found != null)
                {
                    return found;
                }
            }

            if (allowGenerate && !Application.isPlaying && !BuildPipeline.isBuildingPlayer)
            {
                EnsureCompanionShadersGenerated();
                direct = AssetDatabase.LoadAssetAtPath<Shader>(containerPath);
                if (direct != null)
                {
                    return direct;
                }
                if (TryGetMappedShaderName(stockShader.name, out string regeneratedName))
                {
                    return Shader.Find(regeneratedName);
                }
            }

            return null;
        }

        /// <summary>
        /// Generates the official lilToon .lilcontainer custom shader suite under
        /// Assets/OpenAvatarShield_Generated/lilToon/. Uses 3-stage sequential import with
        /// ImportAssetOptions.ForceUpdate so support files and pass containers are imported
        /// before wrapper containers resolve UsePass/Properties, overwriting in place to preserve GUIDs.
        /// </summary>
        public static int EnsureCompanionShadersGenerated()
        {
            if (Application.isPlaying || BuildPipeline.isBuildingPlayer)
            {
                Debug.LogWarning("[OpenAvatarShield] 请在 Edit Mode（退出运行模式）下点击「生成 / 刷新 lilToon 附带着色器」。");
                return 0;
            }

            string outAssetDir = GeneratedRootAssetDir;
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outAbsDir = Path.GetFullPath(Path.Combine(projectRoot, outAssetDir));
            string oasOscIncludePath = ResolveOasIncludePath("OpenAvatarShieldOsc", "OpenAvatarShieldOsc.hlsl");
            string oasTexIncludePath = ResolveOasIncludePath("OpenAvatarShieldTex", "OpenAvatarShieldTex.hlsl");
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

            Directory.CreateDirectory(outAbsDir);

            // Stage 1: Write, refresh & force-reimport the 7 shared official lilToon custom shader support files
            string[] supportFileNames =
            {
                "lilCustomShaderDatas.lilblock",
                "lilCustomShaderProperties.lilblock",
                "lilCustomShaderInsert.lilblock",
                "custom.hlsl",
                "custom_insert.hlsl",
                "oas_fakeshadow_brp.lilblock",
                "oas_pass_fakeshadow.hlsl"
            };
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[0]), BuildDatasBlock(), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[1]), BuildPropertiesBlock(), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[2]), "#include \"custom_insert.hlsl\"\n", utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[3]), BuildCustomHlsl(), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[4]), BuildCustomInsertHlsl(oasOscIncludePath, oasTexIncludePath), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[5]), BuildFakeShadowBrpBlock(), utf8NoBom);
            File.WriteAllText(Path.Combine(outAbsDir, supportFileNames[6]), BuildFakeShadowPassHlsl(), utf8NoBom);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            for (int i = 0; i < supportFileNames.Length; i++)
            {
                AssetDatabase.ImportAsset(
                    outAssetDir + "/" + supportFileNames[i],
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }

            // Stage 2: Write, force-reimport, and register the 3 official ltspass_*.lilcontainer pass providers
            var passPaths = new List<string>(3);
            WritePassContainer(outAbsDir, outAssetDir, "ltspass_opaque.lilcontainer", "ltspass_opaque", 0, "Default", utf8NoBom, passPaths);
            WritePassContainer(outAbsDir, outAssetDir, "ltspass_cutout.lilcontainer", "ltspass_cutout", 1, "Default", utf8NoBom, passPaths);
            WritePassContainer(outAbsDir, outAssetDir, "ltspass_transparent.lilcontainer", "ltspass_transparent", 2, "DefaultTwoSide", utf8NoBom, passPaths);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            foreach (var p in passPaths)
            {
                AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh != null)
                {
                    ShaderUtil.RegisterShader(sh);
                }
            }

            // Stage 3: Write, force-reimport, and register the 10 official lts*.lilcontainer wrappers
            var wrapperPaths = new List<string>(SupportedVariants.Length);
            foreach (var spec in SupportedVariants)
            {
                TryGetMappedShaderName(spec.StockShaderName, out string targetShaderName);
                string wrapperContent = BuildWrapperContainer(spec, targetShaderName);
                File.WriteAllText(Path.Combine(outAbsDir, spec.ContainerFileName), wrapperContent, utf8NoBom);
                wrapperPaths.Add(outAssetDir + "/" + spec.ContainerFileName);
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            foreach (var p in wrapperPaths)
            {
                AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh != null)
                {
                    ShaderUtil.RegisterShader(sh);
                }
            }

            // Stage 4: Verify compilation, Shader properties, hook expansion, and Material probe
            string requiredProp = MeshScramblePass.OscSaltLoPropertyName;
            int errCount = 0;
            int missingPropCount = 0;

            var allContainers = new List<string>(passPaths.Count + wrapperPaths.Count);
            allContainers.AddRange(passPaths);
            allContainers.AddRange(wrapperPaths);

            foreach (var p in allContainers)
            {
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh == null)
                {
                    errCount++;
                    var mainObj = AssetDatabase.LoadMainAssetAtPath(p);
                    string typeName = mainObj != null ? mainObj.GetType().FullName : "null";
                    Debug.LogError($"[OpenAvatarShield] lilToon 容器 '{p}' 导入后不是 Shader（MainAsset={typeName}）。");
                }
                else if (ShaderUtil.ShaderHasError(sh))
                {
                    errCount++;
                    Debug.LogError(
                        $"[OpenAvatarShield] lilToon 附带着色器编译失败 '{sh.name}' ({p}): {DescribeShaderDiagnostics(sh, requiredProp)}");
                }
            }

            foreach (var p in passPaths)
            {
                if (TryReadShaderSourceSubAsset(p, out string passSource) &&
                    (!passSource.Contains("custom.hlsl") || !passSource.Contains("custom_insert.hlsl")))
                {
                    errCount++;
                    Debug.LogError($"[OpenAvatarShield] Pass 容器 '{p}' 源码缺少 custom.hlsl / custom_insert.hlsl 引用！");
                }
            }

            string generatedCustomHlsl = Path.Combine(outAbsDir, "custom.hlsl");
            string generatedCustomInsert = Path.Combine(outAbsDir, "custom_insert.hlsl");
            string generatedFakeShadowPass = Path.Combine(outAbsDir, "oas_pass_fakeshadow.hlsl");
            if (!File.Exists(generatedCustomHlsl) || !File.ReadAllText(generatedCustomHlsl, Encoding.UTF8).Contains("OasOscDecryptVertexWithParams"))
            {
                errCount++;
                Debug.LogError("[OpenAvatarShield] 生成的 custom.hlsl 缺少 OasOscDecryptVertexWithParams 解密调用！");
            }
            if (!File.Exists(generatedCustomInsert) ||
                !File.ReadAllText(generatedCustomInsert, Encoding.UTF8).Contains("OpenAvatarShieldOsc.hlsl") ||
                !File.ReadAllText(generatedCustomInsert, Encoding.UTF8).Contains("OpenAvatarShieldTex.hlsl"))
            {
                errCount++;
                Debug.LogError("[OpenAvatarShield] 生成的 custom_insert.hlsl 缺少 OpenAvatarShieldOsc.hlsl / OpenAvatarShieldTex.hlsl 引用！");
            }
            if (!File.Exists(generatedFakeShadowPass) || !File.ReadAllText(generatedFakeShadowPass, Encoding.UTF8).Contains("OasOscDecryptVertexWithParams"))
            {
                errCount++;
                Debug.LogError("[OpenAvatarShield] 生成的 oas_pass_fakeshadow.hlsl 缺少 OasOscDecryptVertexWithParams 解密调用！");
            }
            string fakeShadowContainerPath = GetContainerAssetPath("lts_fakeshadow.lilcontainer");
            if (TryReadShaderSourceSubAsset(fakeShadowContainerPath, out string fsContainerSource) &&
                (!fsContainerSource.Contains("oas_pass_fakeshadow.hlsl") || !fsContainerSource.Contains("custom.hlsl") || !fsContainerSource.Contains("custom_insert.hlsl")))
            {
                errCount++;
                Debug.LogError($"[OpenAvatarShield] FakeShadow 容器 '{fakeShadowContainerPath}' 源码缺少 oas_pass_fakeshadow.hlsl / custom.hlsl / custom_insert.hlsl 引用！");
            }

            foreach (var p in wrapperPaths)
            {
                Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                bool hasAllProps = sh != null;
                string firstMissing = requiredProp;
                if (sh != null)
                {
                    var probe = new Material(sh);
                    for (int i = 0; i < RequiredCompanionProperties.Length; i++)
                    {
                        string prop = RequiredCompanionProperties[i];
                        if (sh.FindPropertyIndex(prop) < 0 || !probe.HasProperty(prop))
                        {
                            hasAllProps = false;
                            firstMissing = prop;
                            break;
                        }
                    }
                    UnityEngine.Object.DestroyImmediate(probe);
                }

                if (sh == null || !hasAllProps)
                {
                    missingPropCount++;
                    string diag = sh != null
                        ? DescribeShaderDiagnostics(sh, firstMissing)
                        : $"MainAsset={(AssetDatabase.LoadMainAssetAtPath(p)?.GetType().FullName ?? "null")}";
                    Debug.LogError(
                        $"[OpenAvatarShield] 外壳容器 '{p}' 导入后属性校验失败（missingProp='{firstMissing}'）：{diag}");
                }
            }

            Debug.Log(
                $"[OpenAvatarShield] lilToon (.lilcontainer) 附带着色器生成完成：{passPaths.Count} 个 Pass + " +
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
            if (spec.IsStandaloneCustomContainer)
            {
                return
                    $"Shader \"{targetShaderName}\"\n" +
                    "{\n" +
                    "    Properties\n" +
                    "    {\n" +
                    $"        lilProperties \"{spec.PropsBlock}\"\n" +
                    "        lilProperties \"lilCustomShaderProperties.lilblock\"\n" +
                    "    }\n" +
                    "\n" +
                    "    HLSLINCLUDE\n" +
                    "        #include \"custom.hlsl\"\n" +
                    "    ENDHLSL\n" +
                    "\n" +
                    "    lilSubShaderInsert \"lilCustomShaderInsert.lilblock\"\n" +
                    $"    lilSubShaderTags {spec.SubShaderTags}\n" +
                    $"    lilSubShaderBRP \"{spec.BrpUsePass}\"\n" +
                    $"    lilSubShaderURP \"{spec.SrpUsePass}\"\n" +
                    $"    lilSubShaderHDRP \"{spec.SrpUsePass}\"\n" +
                    "\n" +
                    "    CustomEditor \"*LIL_EDITOR_NAME*\"\n" +
                    "}\n";
            }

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

        private static string BuildDatasBlock()
        {
            var sb = new StringBuilder();
            sb.AppendLine("ShaderName \"OpenAvatarShield/lilToon\"");
            sb.AppendLine("EditorName \"lilToon.lilToonInspector\"");
            sb.AppendLine("Replace \"#pragma target 3.5\" \"#pragma target 4.0\"");
            sb.AppendLine("Replace \"#pragma target 3.0\" \"#pragma target 4.0\"");
            return sb.ToString();
        }

        private static string BuildPropertiesBlock()
        {
            return
                $"        // {GeneratorVersionMarker} - OpenAvatarShield (OSC XTEA 56-bit + 0-CRT Texture/Material)\n" +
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
                "        _OasAmplitudeScale (\"OAS Amplitude Scale\", Float) = 1.0\n" +
                "        _OasTexEncrypted (\"OAS Texture Encrypted\", Float) = 0\n" +
                "        _OasMatObfuscated (\"OAS Material Obfuscation Mask\", Float) = 0\n" +
                "        [NoScaleOffset] _OasMainTex (\"OAS Encrypted MainTex\", 2D) = \"white\" {}\n";
        }

        private static string BuildCustomHlsl()
        {
            return
                $"// {GeneratorVersionMarker} - OpenAvatarShield lilToon Custom Macros (OSC XTEA + 0-CRT Tex/Mat)\n" +
                "#define LIL_REQUIRE_APP_NORMAL\n" +
                "#define LIL_REQUIRE_APP_TANGENT\n" +
                "#define LIL_REQUIRE_APP_TEXCOORD3\n" +
                "#define LIL_REQUIRE_APP_TEXCOORD4\n" +
                "\n" +
                "#define LIL_CUSTOM_PROPERTIES \\\n" +
                "    float _OasKey0; float _OasKey1; float _OasKey2; float _OasKey3; \\\n" +
                "    float _OasKey4; float _OasKey5; float _OasKey6; float _OasKey7; \\\n" +
                "    float _OasSaltLo; float _OasSaltHi; float _OasAmplitudeScale; \\\n" +
                "    float _OasTexEncrypted; float _OasMatObfuscated; \\\n" +
                "    float4 _OasMainTex_TexelSize;\n" +
                "\n" +
                "#define LIL_CUSTOM_TEXTURES \\\n" +
                "    TEXTURE2D(_OasMainTex);\n" +
                "\n" +
                "#define LIL_CUSTOM_VERTEX_OS \\\n" +
                "    { float3 _oasPos = positionOS.xyz; float4 _oasMeta = float4(input.uv3, input.uv4); OasOscDecryptVertexWithParams(_oasPos, input.normalOS, input.tangentOS, _oasMeta, _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi, _OasAmplitudeScale); positionOS.xyz = _oasPos; OAS_SYNC_INPUT_POS(_oasPos); }\n" +
                "\n" +
                "#define OVERRIDE_MAIN \\\n" +
                "    if (fmod(floor(_OasMatObfuscated + 0.5), 2.0) >= 0.5) { fd.uvMain = OasOscDecryptMainUv(fd.uvMain, _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi); } \\\n" +
                "    if (_OasTexEncrypted > 0.5) { float2 _oasDx = ddx(fd.uvMain); float2 _oasDy = ddy(fd.uvMain); uint _oasPerm = 0u; float2 _oasDstUv = OasOscComputeFeistelUv(fd.uvMain, _OasMainTex_TexelSize, _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi, _oasPerm); float4 _oasEnc = LIL_SAMPLE_2D_GRAD(_OasMainTex, sampler_MainTex, _oasDstUv, _oasDx, _oasDy); fd.col = float4(OasUnpermuteRgb3(_oasEnc.rgb, _oasPerm), _oasEnc.a); } \\\n" +
                "    else { LIL_GET_MAIN_TEX } \\\n" +
                "    LIL_APPLY_MAIN_TONECORRECTION \\\n" +
                "    fd.col *= OasOscDecryptColor(_Color, _OasMatObfuscated, 1u, _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7, _OasSaltLo, _OasSaltHi);\n";
        }

        private static string BuildCustomInsertHlsl(string oasOscIncludePath, string oasTexIncludePath)
        {
            return
                $"// {GeneratorVersionMarker} - OpenAvatarShield HLSL Include\n" +
                "#define OAS_SKIP_UNIFORM_DECLARATIONS\n" +
                $"#include \"{oasOscIncludePath}\"\n" +
                $"#include \"{oasTexIncludePath}\"\n" +
                "#ifndef OAS_SYNC_INPUT_POS\n" +
                "    #if defined(LIL_PASS_MOTIONVECTORS)\n" +
                "        #define OAS_SYNC_INPUT_POS(p)\n" +
                "    #else\n" +
                "        #define OAS_SYNC_INPUT_POS(p) input.positionOS.xyz = (p);\n" +
                "    #endif\n" +
                "#endif\n";
        }

        private static string BuildFakeShadowBrpBlock()
        {
            return
                "    SubShader\n" +
                "    {\n" +
                "        Tags {*LIL_SUBSHADER_TAGS*}\n" +
                "        HLSLINCLUDE\n" +
                "            *LIL_SHADER_SETTING*\n" +
                "            #pragma target 4.0\n" +
                "            #pragma fragmentoption ARB_precision_hint_fastest\n" +
                "            #define LIL_FAKESHADOW\n" +
                "\n" +
                "            #pragma lil_skip_variants_shadows\n" +
                "            #pragma lil_skip_variants_lightmaps\n" +
                "            #pragma lil_skip_variants_decals\n" +
                "            #pragma lil_skip_variants_addlight\n" +
                "            #pragma lil_skip_variants_addlightshadows\n" +
                "            #pragma lil_skip_variants_probevolumes\n" +
                "            #pragma lil_skip_variants_ao\n" +
                "            #pragma lil_skip_variants_reflections\n" +
                "        ENDHLSL\n" +
                "\n" +
                "        *LIL_INSERT_PASS_PRE*\n" +
                "\n" +
                "        Pass\n" +
                "        {\n" +
                "            Name \"FORWARD\"\n" +
                "            Tags {\"LightMode\" = \"*LIL_LIGHTMODE_FORWARD_0*\"}\n" +
                "\n" +
                "            Stencil\n" +
                "            {\n" +
                "                Ref [_StencilRef]\n" +
                "                ReadMask [_StencilReadMask]\n" +
                "                WriteMask [_StencilWriteMask]\n" +
                "                Comp [_StencilComp]\n" +
                "                Pass [_StencilPass]\n" +
                "                Fail [_StencilFail]\n" +
                "                ZFail [_StencilZFail]\n" +
                "            }\n" +
                "            Cull [_Cull]\n" +
                "            ZClip [_ZClip]\n" +
                "            ZWrite [_ZWrite]\n" +
                "            ZTest [_ZTest]\n" +
                "            ColorMask [_ColorMask]\n" +
                "            Offset [_OffsetFactor], [_OffsetUnits]\n" +
                "            BlendOp [_BlendOp], [_BlendOpAlpha]\n" +
                "            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]\n" +
                "            AlphaToMask [_AlphaToMask]\n" +
                "\n" +
                "            HLSLPROGRAM\n" +
                "\n" +
                "            #pragma vertex vert\n" +
                "            #pragma fragment frag\n" +
                "            #pragma lil_multi_compile_forward\n" +
                "\n" +
                "            #include \"Includes/lil_pipeline_brp.hlsl\"\n" +
                "            #include \"Includes/lil_common.hlsl\"\n" +
                "            *LIL_SUBSHADER_INSERT*\n" +
                "\n" +
                "            #include \"Includes/lil_common_appdata.hlsl\"\n" +
                "            #include \"oas_pass_fakeshadow.hlsl\"\n" +
                "\n" +
                "            *LIL_SUBSHADER_INSERT_POST*\n" +
                "            ENDHLSL\n" +
                "        }\n" +
                "\n" +
                "        *LIL_INSERT_PASS_POST*\n" +
                "    }\n" +
                "    Fallback \"Unlit/Texture\"\n";
        }

        private static string BuildFakeShadowPassHlsl()
        {
            return
                $"// {GeneratorVersionMarker} - OpenAvatarShield lilToon FakeShadow Pass (OSC XTEA + 0-CRT Tex/Mat)\n" +
                "#ifndef OAS_PASS_FORWARD_FAKESHADOW_INCLUDED\n" +
                "#define OAS_PASS_FORWARD_FAKESHADOW_INCLUDED\n" +
                "\n" +
                "#if !defined(LIL_CUSTOM_V2F_MEMBER)\n" +
                "    #define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7)\n" +
                "#endif\n" +
                "\n" +
                "struct v2f\n" +
                "{\n" +
                "    float4 positionCS   : SV_POSITION;\n" +
                "    float2 uv0          : TEXCOORD0;\n" +
                "    LIL_VERTEXLIGHT_FOG_COORDS(1)\n" +
                "    #if defined(LIL_HDRP) || defined(LIL_V2F_FORCE_POSITION_WS)\n" +
                "        float3 positionWS   : TEXCOORD2;\n" +
                "    #endif\n" +
                "    LIL_CUSTOM_V2F_MEMBER(3,4,5,6,7,8,9,10)\n" +
                "    LIL_VERTEX_INPUT_INSTANCE_ID\n" +
                "    LIL_VERTEX_OUTPUT_STEREO\n" +
                "};\n" +
                "\n" +
                "v2f vert(appdata input)\n" +
                "{\n" +
                "    v2f output;\n" +
                "    LIL_INITIALIZE_STRUCT(v2f, output);\n" +
                "\n" +
                "    if(_Invisible) return output;\n" +
                "\n" +
                "    LIL_SETUP_INSTANCE_ID(input);\n" +
                "    LIL_TRANSFER_INSTANCE_ID(input, output);\n" +
                "    LIL_INITIALIZE_VERTEX_OUTPUT_STEREO(output);\n" +
                "\n" +
                "    float3 _oasPos = input.positionOS.xyz;\n" +
                "    float4 _oasMeta = float4(input.uv3, input.uv4);\n" +
                "    OasOscDecryptVertexWithParams(\n" +
                "        _oasPos, input.normalOS, input.tangentOS, _oasMeta,\n" +
                "        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,\n" +
                "        _OasSaltLo, _OasSaltHi, _OasAmplitudeScale);\n" +
                "    input.positionOS.xyz = _oasPos;\n" +
                "\n" +
                "    LIL_VERTEX_POSITION_INPUTS(input.positionOS, vertexInput);\n" +
                "    #if defined(LIL_HDRP)\n" +
                "        LIL_VERTEX_NORMAL_INPUTS(input.normalOS, vertexNormalInput);\n" +
                "        lilFragData fd = lilInitFragData();\n" +
                "        LIL_GET_HDRPDATA(vertexInput,fd);\n" +
                "        float3 lightColor;\n" +
                "        float3 lightDirection;\n" +
                "        lilGetLightDirectionAndColor(lightDirection, lightColor, posInput);\n" +
                "        lightDirection = normalize(lightDirection * Luminance(lightColor) + unity_SHAr.xyz * 0.333333 + unity_SHAg.xyz * 0.333333 + unity_SHAb.xyz * 0.333333 + float3(0.0,0.001,0.0));\n" +
                "        output.positionWS = vertexInput.positionWS;\n" +
                "    #else\n" +
                "        float3 _oasFsVec = mul((float3x3)LIL_MATRIX_M, _FakeShadowVector.xyz);\n" +
                "        float _oasFsLenSq = dot(_oasFsVec, _oasFsVec);\n" +
                "        float3 _oasFsDir = (_oasFsLenSq > 1e-12) ? (_oasFsVec * rsqrt(_oasFsLenSq)) : float3(0.0, 0.0, 0.0);\n" +
                "        float3 lightDirection = normalize(lilGetLightDirection() + length(_FakeShadowVector.xyz) * _oasFsDir);\n" +
                "    #endif\n" +
                "    float4 lightShift = mul(LIL_MATRIX_VP, float4(lightDirection * _FakeShadowVector.w, 0));\n" +
                "    output.positionCS = vertexInput.positionCS;\n" +
                "    output.positionCS -= lightShift;\n" +
                "    output.uv0 = input.uv0 * _MainTex_ST.xy + _MainTex_ST.zw;\n" +
                "    LIL_TRANSFER_FOG(vertexInput, output);\n" +
                "\n" +
                "    return output;\n" +
                "}\n" +
                "\n" +
                "float4 frag(v2f input) : SV_Target\n" +
                "{\n" +
                "    LIL_SETUP_INSTANCE_ID(input);\n" +
                "    LIL_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);\n" +
                "    lilFragData fd = lilInitFragData();\n" +
                "\n" +
                "    fd.uv0 = input.uv0;\n" +
                "    if (fmod(floor(_OasMatObfuscated + 0.5), 2.0) >= 0.5)\n" +
                "    {\n" +
                "        fd.uv0 = OasOscDecryptMainUv(\n" +
                "            fd.uv0,\n" +
                "            _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,\n" +
                "            _OasSaltLo, _OasSaltHi);\n" +
                "    }\n" +
                "    #if defined(LIL_HDRP) || defined(LIL_V2F_FORCE_POSITION_WS)\n" +
                "        fd.positionWS = input.positionWS;\n" +
                "    #endif\n" +
                "    LIL_GET_HDRPDATA(input,fd);\n" +
                "    #if defined(LIL_HDRP)\n" +
                "        fd.V = normalize(lilViewDirection(fd.positionWS));\n" +
                "    #endif\n" +
                "    if (_OasTexEncrypted > 0.5)\n" +
                "    {\n" +
                "        float2 _oasDx = ddx(fd.uv0);\n" +
                "        float2 _oasDy = ddy(fd.uv0);\n" +
                "        uint _oasPerm = 0u;\n" +
                "        float2 _oasDstUv = OasOscComputeFeistelUv(\n" +
                "            fd.uv0, _OasMainTex_TexelSize,\n" +
                "            _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,\n" +
                "            _OasSaltLo, _OasSaltHi, _oasPerm);\n" +
                "        float4 _oasEnc = LIL_SAMPLE_2D_GRAD(_OasMainTex, sampler_MainTex, _oasDstUv, _oasDx, _oasDy);\n" +
                "        fd.col = float4(OasUnpermuteRgb3(_oasEnc.rgb, _oasPerm), _oasEnc.a);\n" +
                "    }\n" +
                "    else\n" +
                "    {\n" +
                "        fd.col = LIL_SAMPLE_2D(_MainTex, sampler_MainTex, fd.uv0);\n" +
                "    }\n" +
                "    fd.col *= OasOscDecryptColor(\n" +
                "        _Color, _OasMatObfuscated, 1u,\n" +
                "        _OasKey0, _OasKey1, _OasKey2, _OasKey3, _OasKey4, _OasKey5, _OasKey6, _OasKey7,\n" +
                "        _OasSaltLo, _OasSaltHi);\n" +
                "    LIL_HDRP_DEEXPOSURE(fd.col);\n" +
                "    float4 fogColor = float4(1,1,1,1);\n" +
                "    LIL_APPLY_FOG_COLOR(fd.col, input, fogColor);\n" +
                "    return fd.col;\n" +
                "}\n" +
                "\n" +
                "#endif\n";
        }

        private static string ResolveOasIncludePath(string fileStem, string fileName)
        {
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

        [MenuItem("Tools/OpenAvatarShield/Generate lilToon Companion Shaders")]
        public static void MenuGenerate()
        {
            if (!IsLilToonInstalled())
            {
                EditorUtility.DisplayDialog("OpenAvatarShield", "lilToon is not installed in this Unity project.", "OK");
                return;
            }
            int count = EnsureCompanionShadersGenerated();
            Debug.Log($"[OpenAvatarShield] Generated {count} lilToon companion shader(s) under {GeneratedRootAssetDir}.");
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
