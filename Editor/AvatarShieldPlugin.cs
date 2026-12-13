using System;
using System.IO;
using nadena.dev.ndmf;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.Core;
#endif

[assembly: ExportsPlugin(typeof(OpenAvatarShield.Editor.AvatarShieldPlugin))]

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Top-level NDMF plugin entry for OpenAvatarShield (v1.0.1).
    /// Key-isolated 56-bit OSC XTEA-64/128: key lives only in the external authenticated local vault,
    /// zero LUTs, zero CRTs, 1-state FX pass-through.
    /// </summary>
    internal sealed class AvatarShieldPlugin : Plugin<AvatarShieldPlugin>
    {
        public const string EditorPrefsPassphraseKey = "OpenAvatarShield.VaultPassphrase";

        public override string QualifiedName => "dev.open-avatar-shield.vrc";

        public override string DisplayName => "OpenAvatarShield";

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving)
                .Run("Snapshot OpenAvatarShield Config & Initialize Encryption Context", ctx =>
                {
                    var state = ctx.GetState<ShieldBuildContext>();
                    var config = ctx.AvatarRootObject.GetComponent<AvatarShieldConfig>();
                    if (config == null || config.options == null || !config.options.enabled)
                    {
                        state.Enabled = false;
                        return;
                    }

                    var src = config.options;
                    state.Options = new ShieldOptions
                    {
                        enabled = src.enabled,
                        lockedMode = src.lockedMode,
                        fallbackReplacementObject = src.fallbackReplacementObject,
                        useDefaultVrcRobotFallback = src.useDefaultVrcRobotFallback,
                        autoMergeFallbackArmature = src.autoMergeFallbackArmature,
                        autoCreateProgressBar = src.autoCreateProgressBar,
                        customProgressBarRenderer = src.customProgressBarRenderer,
                        progressBarDuration = src.progressBarDuration,
                        progressBarLocalOffset = src.progressBarLocalOffset,
                        progressBarSize = src.progressBarSize,
                        bindBlueprintId = src.bindBlueprintId,
                        bindBlueprintSalt = src.bindBlueprintSalt,
                        autoEmptyShellPreUpload = src.autoEmptyShellPreUpload,
                        overrideBlueprintId = src.overrideBlueprintId,
                        syncProtocolMode = src.syncProtocolMode,
                        oscParamPrefix = src.oscParamPrefix,
                        vaultFilePath = src.vaultFilePath,
                        allowPlayModeLocalUnlock = src.allowPlayModeLocalUnlock,
                        scrambleAmplitude = src.scrambleAmplitude,
                        maxJointLbsError = src.maxJointLbsError,
                        rigidVerticesOnly = src.rigidVerticesOnly,
                        metadataUvChannel = src.metadataUvChannel,
                        includeStaticMeshRenderers = src.includeStaticMeshRenderers,
                        encryptMainTextures = src.encryptMainTextures,
                        isolateMainTexSlot = src.isolateMainTexSlot,
                        compressEncryptedTextures = src.compressEncryptedTextures,
                        obfuscateMaterialParams = src.obfuscateMaterialParams,
                        autoAdaptLilToon = src.autoAdaptLilToon,
                        autoSwapUnsupportedShaders = src.autoSwapUnsupportedShaders,
                        enableMemeNameObfuscation = src.enableMemeNameObfuscation,
                        memeSkipInPlayMode = src.memeSkipInPlayMode,
                        memeTokensCsv = src.memeTokensCsv,
                        memeNameTokenLength = src.memeNameTokenLength,
                        memeObfuscateBlendShapes = src.memeObfuscateBlendShapes,
                        preserveMmdBlendShapes = src.preserveMmdBlendShapes,
                        preserveBaseVisemeAndEyelidBlendShapes = src.preserveBaseVisemeAndEyelidBlendShapes,
                        memeObfuscateNonBoneObjects = src.memeObfuscateNonBoneObjects,
                        preserveMmdBodyObject = src.preserveMmdBodyObject,
                        memeObfuscateAssetNames = src.memeObfuscateAssetNames,
                        memeObfuscateAnimatorInternals = src.memeObfuscateAnimatorInternals,
                        memeObfuscateLocalParameters = src.memeObfuscateLocalParameters,
                        injectFxLayer = src.injectFxLayer,
                        randomizeParameterNames = src.randomizeParameterNames,
                        excludedRenderers = src.excludedRenderers ?? Array.Empty<Renderer>()
                    };

                    if (state.Options.fallbackReplacementObject != null)
                    {
                        var fb = state.Options.fallbackReplacementObject;
                        bool isChild = fb.scene.IsValid() && fb.transform.IsChildOf(ctx.AvatarRootObject.transform);
                        bool isAsset = !fb.scene.IsValid() || PrefabUtility.IsPartOfPrefabAsset(fb);
                        if (isChild)
                        {
                            state.ActiveFallbackObject = fb;
                            foreach (var r in fb.GetComponentsInChildren<Renderer>(true))
                            {
                                state.ExcludedRenderers.Add(r);
                                state.FallbackRenderers.Add(r);
                            }
                        }
                        else if (!isAsset)
                        {
                            Debug.LogWarning(
                                $"[OpenAvatarShield] 替代模型对象 '{fb.name}' 不是当前 Avatar 的子物体（也不是工程预制体），已忽略。请将其拖入 Avatar 根节点下或直接拖入 Project 里的 Prefab/FBX。");
                            state.Options.fallbackReplacementObject = null;
                        }
                    }

                    if (state.Options.customProgressBarRenderer != null)
                    {
                        if (state.Options.customProgressBarRenderer.transform.IsChildOf(ctx.AvatarRootObject.transform))
                        {
                            state.ExcludedRenderers.Add(state.Options.customProgressBarRenderer);
                        }
                        else
                        {
                            Debug.LogWarning(
                                $"[OpenAvatarShield] 自定义进度条渲染器 '{state.Options.customProgressBarRenderer.name}' 不是当前 Avatar 的子物体，已忽略。");
                            state.Options.customProgressBarRenderer = null;
                        }
                    }

                    if (state.Options.excludedRenderers != null)
                    {
                        foreach (var r in state.Options.excludedRenderers)
                        {
                            if (r != null)
                            {
                                state.ExcludedRenderers.Add(r);
                            }
                        }
                    }

                    state.IsPlayMode = Application.isPlaying && !BuildPipeline.isBuildingPlayer;
                    state.EffectiveBlueprintId = ResolveBlueprintId(ctx.AvatarRootObject, state.Options);

                    // 2-Step Empty-Shell Pre-Upload: on real uploads of a brand-new avatar with no official avtr_ ID,
                    // upload a tiny empty shell first so VRChat assigns avtr_ without ever uploading unsalted real assets.
                    if (!state.IsPlayMode &&
                        state.Options.bindBlueprintId &&
                        state.Options.bindBlueprintSalt &&
                        state.Options.autoEmptyShellPreUpload &&
                        !XteaCipher.IsOfficialBlueprintId(state.EffectiveBlueprintId))
                    {
                        state.IsEmptyShellPreUpload = true;
                        state.Enabled = false;
                        BlueprintPreRegisterHelper.MarkEmptyShellPreUploadStarted(StableRootName(ctx.AvatarRootObject));
                        UnityEngine.Object.DestroyImmediate(config);
                        return;
                    }

                    InitializeEncryptionContext(state);

                    state.Enabled = true;
                    UnityEngine.Object.DestroyImmediate(config);
                });

            InPhase(BuildPhase.Transforming)
                .BeforePlugin("nadena.dev.modular-avatar")
                .Run(FallbackPreparePass.Instance);

            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("net.rs64.tex-trans-tool")
                .AfterPlugin("com.anatawa12.avatar-optimizer")
                .AfterPlugin("nadena.dev.modular-avatar")
                .AfterPlugin("com.vrcfury.vrcfury")
                .AfterPlugin("com.github.meshia")
                .AfterPlugin("jp.lilxyzw.ndmf-mesh-simplifier")
                .AfterPlugin("com.d4rkpl4y3r.avatar-optimizer")
                .Run(EmptyShellPreUploadPass.Instance)
                .Then.Run(MeshScramblePass.Instance)
                .Then.Run(MaterialPatchPass.Instance)
                .Then.Run(TextureScramblePass.Instance)
                .Then.Run(AnimatorKeyPass.Instance)
                .Then.Run(MemeNameObfuscatePass.Instance);
        }

        protected override void OnUnhandledException(Exception e)
        {
            Debug.LogException(e);
            ErrorReport.ReportException(e);
        }

        private static void InitializeEncryptionContext(ShieldBuildContext state)
        {
            byte[] rawLimbs = XteaCipher.GenerateRandomKey56();
            bool useAvtrSalt = state.Options.bindBlueprintSalt;
            byte[] effectiveLimbs = useAvtrSalt
                ? XteaCipher.DeriveBlueprintSaltedLimbs(rawLimbs, state.EffectiveBlueprintId)
                : rawLimbs;

            var (randSaltLo, randSaltHi) = XteaCipher.GeneratePublicSalts24();
            var (saltLo, saltHi) = useAvtrSalt
                ? XteaCipher.MixBlueprintIntoPublicSalts24(randSaltLo, randSaltHi, state.EffectiveBlueprintId)
                : (randSaltLo, randSaltHi);

            var (kLo, kHi) = XteaCipher.PackLimbs(effectiveLimbs);
            var (k0, k1, k2, k3) = XteaCipher.ExpandKey128(kLo, kHi, saltLo, saltHi);

            state.VaultRawKeyLimbs = rawLimbs;
            state.OscKeyLimbs = effectiveLimbs;
            state.OscSaltLo = saltLo;
            state.OscSaltHi = saltHi;
            state.XteaK0 = k0;
            state.XteaK1 = k1;
            state.XteaK2 = k2;
            state.XteaK3 = k3;

            string basePrefix = string.IsNullOrWhiteSpace(state.Options.oscParamPrefix)
                ? "OAS_K_"
                : state.Options.oscParamPrefix.Trim();

            string shortSaltHex = (saltLo & 0xFFFFu).ToString("x4");
            state.ResolvedOscParamPrefix = state.Options.randomizeParameterNames
                ? (basePrefix + shortSaltHex + "_")
                : basePrefix;

            if (state.IsPlayMode)
            {
                state.VaultSavedPath = "(Play Mode 内存临时密钥，未写入磁盘)";
                return;
            }

            string passphrase = EditorPrefs.GetString(EditorPrefsPassphraseKey, string.Empty);
            if (string.IsNullOrEmpty(passphrase))
            {
                Debug.LogError(
                    "[OpenAvatarShield] 本地密钥库口令为空！请先在 Inspector 的「本地密钥库口令」密码框输入口令后再上传/构建。");
            }

            string syncMode = state.Options.syncProtocolMode == OscSyncProtocolMode.Async20Tdm ? "async20" : "sync64";
            string vaultPath = VaultCrypto.ResolveAvatarVaultPath(state.Options.vaultFilePath, state.EffectiveBlueprintId);
            VaultCrypto.SaveOrUpdateVaultEntry(
                vaultPath,
                passphrase,
                state.EffectiveBlueprintId,
                rawLimbs,
                state.ResolvedOscParamPrefix,
                syncMode: syncMode,
                avtrSalted: useAvtrSalt);

            ClearStaleVrcOscAvatarCache(state.EffectiveBlueprintId);
            state.VaultSavedPath = vaultPath;
        }

        /// <summary>
        /// Deletes stale VRChat local OSC avatar parameter caches (%LOCALAPPDATA%Low\VRChat\VRChat\OSC\usr_*\Avatars\{avtr}.json)
        /// on real uploads so VRChat regenerates fresh OAS_K_* mappings (prevents silent OSC drops after empty-shell pre-upload
        /// or switching between 64-bit and 20-bit protocols).
        /// </summary>
        private static void ClearStaleVrcOscAvatarCache(string blueprintId)
        {
            if (!XteaCipher.IsOfficialBlueprintId(blueprintId))
            {
                return;
            }

            try
            {
                var oscRoots = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localAppData))
                {
                    oscRoots.Add(Path.Combine(localAppData + "Low", "VRChat", "VRChat", "OSC"));
                }
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(userProfile))
                {
                    oscRoots.Add(Path.Combine(userProfile, "AppData", "LocalLow", "VRChat", "VRChat", "OSC"));
                }

                string targetName = blueprintId.Trim() + ".json";
                foreach (string oscRoot in oscRoots)
                {
                    if (!Directory.Exists(oscRoot))
                    {
                        continue;
                    }
                    foreach (string userDir in Directory.GetDirectories(oscRoot))
                    {
                        string avatarJson = Path.Combine(userDir, "Avatars", targetName);
                        if (File.Exists(avatarJson))
                        {
                            File.Delete(avatarJson);
                        }
                    }
                }
            }
            catch
            {
                // Best-effort cache cleanup; never fail a build.
            }
        }

        internal static string ResolveBlueprintId(GameObject avatarRoot, ShieldOptions options)
        {
            if (options != null && !string.IsNullOrWhiteSpace(options.overrideBlueprintId))
            {
                return options.overrideBlueprintId.Trim();
            }

            if (options != null && options.bindBlueprintId && avatarRoot != null)
            {
#if OAS_VRCSDK3_AVATARS
                var pm = avatarRoot.GetComponent<PipelineManager>();
                if (pm != null && !string.IsNullOrWhiteSpace(pm.blueprintId))
                {
                    return pm.blueprintId.Trim();
                }
#endif
                string stableName = StableRootName(avatarRoot);
                if (WarnedBlueprintNames.Add(stableName))
                {
                    Debug.LogWarning(
                        $"[OpenAvatarShield] PipelineManager.blueprintId 为空（'{stableName}'），已回退使用模型名作为蓝图 ID（正常现象，仅提示一次）。" +
                        "上传一次或填写「手动指定蓝图 ID」可固定绑定。");
                }
            }

            return avatarRoot != null ? StableRootName(avatarRoot) : "OpenAvatarShield_Default";
        }

        private static readonly System.Collections.Generic.HashSet<string> WarnedBlueprintNames =
            new System.Collections.Generic.HashSet<string>();

        private static string StableRootName(GameObject root)
        {
            string n = root.name;
            while (n.EndsWith("(Clone)", StringComparison.Ordinal))
            {
                n = n.Substring(0, n.Length - "(Clone)".Length).TrimEnd();
            }
            return n;
        }
    }
}
