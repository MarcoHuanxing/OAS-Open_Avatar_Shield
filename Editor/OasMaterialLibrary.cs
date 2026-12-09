using System;
using System.Collections.Generic;
using System.IO;
using OpenAvatarShield.Runtime;
using UnityEditor;
using UnityEngine;

namespace OpenAvatarShield.Editor
{
    /// <summary>Persistent map: original (source) material -> generated OAS material asset.</summary>
    internal sealed class OasMaterialMap : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public Material source;
            public Material generated;
        }

        public List<Entry> entries = new List<Entry>();

        public Entry Find(Material src)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] != null && entries[i].source == src)
                {
                    return entries[i];
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Pre-generates real .mat assets (bound to the lilToon companion shader) for stock lilToon materials,
    /// so build time only swaps materials instead of resolving shaders on the fly.
    /// </summary>
    internal static class OasMaterialLibrary
    {
        public const string RootDir = "Assets/OpenAvatarShield_Generated/Materials";

        private static string MapPath(ShieldMode mode)
        {
            return $"{RootDir}/OAS_MaterialMap_{LilToonAdapter.GetModeFolder(mode)}.asset";
        }

        private static void EnsureFolder(string assetFolder)
        {
            if (AssetDatabase.IsValidFolder(assetFolder))
            {
                return;
            }
            string parent = Path.GetDirectoryName(assetFolder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(assetFolder));
        }

        private static OasMaterialMap LoadMap(ShieldMode mode)
        {
            string path = MapPath(mode);
            var map = AssetDatabase.LoadAssetAtPath<OasMaterialMap>(path);
            if (map == null)
            {
                EnsureFolder(RootDir);
                map = ScriptableObject.CreateInstance<OasMaterialMap>();
                AssetDatabase.CreateAsset(map, path);
            }
            return map;
        }

        private static string Sanitize(string n)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                n = n.Replace(c, '_');
            }
            return n;
        }

        /// <summary>
        /// Copies every property that exists in BOTH shaders from src to dst, WITHOUT replacing dst's property sheet.
        /// (Material.CopyPropertiesFromMaterial overwrites the saved-property table with src's, which drops the
        /// companion-only properties such as _OasSaltLo and makes HasProperty() return false.)
        /// </summary>
        public static void CopyCommonProperties(Material dst, Material src)
        {
            Shader ss = src.shader;
            int n = ss.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                string name = ss.GetPropertyName(i);
                if (!dst.HasProperty(name))
                {
                    continue;
                }
                int di = dst.shader.FindPropertyIndex(name);
                if (di < 0 || dst.shader.GetPropertyType(di) != ss.GetPropertyType(i))
                {
                    continue;
                }
                switch (ss.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        dst.SetColor(name, src.GetColor(name));
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        dst.SetVector(name, src.GetVector(name));
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        dst.SetFloat(name, src.GetFloat(name));
                        break;
#if UNITY_2021_1_OR_NEWER
                    case UnityEngine.Rendering.ShaderPropertyType.Int:
                        dst.SetInteger(name, src.GetInteger(name));
                        break;
#endif
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        dst.SetTexture(name, src.GetTexture(name));
                        dst.SetTextureOffset(name, src.GetTextureOffset(name));
                        dst.SetTextureScale(name, src.GetTextureScale(name));
                        break;
                }
            }
            dst.shaderKeywords = src.shaderKeywords;
            dst.renderQueue = src.renderQueue;
            dst.enableInstancing = src.enableInstancing;
            dst.doubleSidedGI = src.doubleSidedGI;
            dst.globalIlluminationFlags = src.globalIlluminationFlags;
        }

        /// <summary>
        /// Returns the generated OAS material for a stock lilToon source material (creating/updating it if needed),
        /// or null (with error set when something is wrong) if the source is not a stock lilToon material.
        /// </summary>
        public static Material GetOrCreate(Material src, ShieldMode mode, bool regenerate, out string error, bool persist = false)
        {
            try
            {
                return GetOrCreateInner(src, mode, regenerate, persist, out error);
            }
            catch (Exception e)
            {
                error = "生成材质时抛出异常: " + e;
                return null;
            }
        }

        private static void Dirty(UnityEngine.Object o)
        {
            if (o != null && EditorUtility.IsPersistent(o))
            {
                EditorUtility.SetDirty(o);
            }
        }

        /// <summary>
        /// persist=false (NDMF build / ApplyOnPlay): NEVER writes to AssetDatabase. Reuses an already persisted
        /// generated material if one exists, otherwise returns a transient in-memory material (caller destroys it
        /// if !EditorUtility.IsPersistent).
        /// persist=true (Inspector button, Edit Mode only): creates/updates .mat assets and the map asset.
        /// </summary>
        private static Material GetOrCreateInner(Material src, ShieldMode mode, bool regenerate, bool persist, out string error)
        {
            error = null;
            if (src == null || !LilToonAdapter.IsStockLilToonShader(src.shader))
            {
                return null;
            }

            string requiredProp = MeshScramblePass.GetRequiredPropertyName(mode);
            Shader target = LilToonAdapter.TryResolveCompanionShader(src.shader, mode, allowGenerate: false);
            if (target == null && persist && !Application.isPlaying && !BuildPipeline.isBuildingPlayer)
            {
                target = LilToonAdapter.TryResolveCompanionShader(src.shader, mode, allowGenerate: true);
            }
            if (target == null)
            {
                error = $"未找到 '{src.shader.name}' 对应的附带着色器，请先点「生成 / 刷新 lilToon 附带着色器」。";
                return null;
            }
            if (target.FindPropertyIndex(requiredProp) < 0)
            {
                error = $"附带着色器缺少属性 '{requiredProp}'：{LilToonAdapter.DescribeShaderDiagnostics(target, requiredProp)}";
                return null;
            }

            if (!persist)
            {
                // Read-only lookup of a previously generated asset (no AssetDatabase writes).
                var roMap = AssetDatabase.LoadAssetAtPath<OasMaterialMap>(MapPath(mode));
                OasMaterialMap.Entry roEntry = roMap != null ? roMap.Find(src) : null;
                if (roEntry != null && roEntry.generated != null && roEntry.generated.shader == target &&
                    roEntry.generated.HasProperty(requiredProp))
                {
                    return roEntry.generated;
                }

                var transient = new Material(target);
                CopyCommonProperties(transient, src);
                transient.name = src.name + "_OAS";
                if (!transient.HasProperty(requiredProp))
                {
                    UnityEngine.Object.DestroyImmediate(transient);
                    error = $"新建材质仍缺少属性 '{requiredProp}'：{LilToonAdapter.DescribeShaderDiagnostics(target, requiredProp)}";
                    return null;
                }
                return transient;
            }

            OasMaterialMap map = LoadMap(mode);
            OasMaterialMap.Entry entry = map != null ? map.Find(src) : null;
            if (entry != null && entry.generated != null && entry.generated.shader == target && !regenerate)
            {
                return entry.generated;
            }

            Material gen = entry != null ? entry.generated : null;
            if (gen == null)
            {
                string dir = $"{RootDir}/{LilToonAdapter.GetModeFolder(mode)}";
                EnsureFolder(dir);
                string path = AssetDatabase.GenerateUniqueAssetPath($"{dir}/{Sanitize(src.name)}_OAS.mat");
                gen = new Material(target);
                CopyCommonProperties(gen, src);
                gen.name = Path.GetFileNameWithoutExtension(path);
                AssetDatabase.CreateAsset(gen, path);
                // CreateAsset may reload/unload objects: re-acquire the persistent instance.
                Material reloaded = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (reloaded != null)
                {
                    gen = reloaded;
                }
            }
            else
            {
                if (gen.shader != target)
                {
                    gen.shader = target;
                }
                CopyCommonProperties(gen, src);
            }
            gen.renderQueue = src.renderQueue;

            if (gen == null || !gen.HasProperty(requiredProp))
            {
                error = $"生成材质 '{(gen != null ? gen.name : "null")}' 仍缺少属性 '{requiredProp}'：{LilToonAdapter.DescribeShaderDiagnostics(target, requiredProp)}";
                return null;
            }

            // Re-fetch the map AFTER asset creation (the earlier instance may have been unloaded => fake-null).
            map = LoadMap(mode);
            if (map == null)
            {
                error = "无法加载或创建材质映射资产 " + MapPath(mode);
                return gen;
            }
            entry = map.Find(src);
            if (entry == null)
            {
                entry = new OasMaterialMap.Entry { source = src };
                map.entries.Add(entry);
            }
            entry.generated = gen;
            Dirty(gen);
            Dirty(map);
            return gen;
        }

        /// <summary>Generates OAS materials for every stock lilToon material found on the avatar.</summary>
        public static int GenerateForAvatar(GameObject root, ShieldMode mode, bool regenerate)
        {
            if (root == null)
            {
                return 0;
            }
            var seen = new HashSet<Material>();
            int ok = 0;
            int failed = 0;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null || !seen.Add(m) || !LilToonAdapter.IsStockLilToonShader(m.shader))
                    {
                        continue;
                    }
                    Material gen = GetOrCreate(m, mode, regenerate, out string err, persist: true);
                    if (gen != null)
                    {
                        ok++;
                    }
                    else
                    {
                        failed++;
                        Debug.LogError($"[OpenAvatarShield] 材质 '{m.name}' 生成失败：{err}");
                    }
                }
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[OpenAvatarShield] 已为 '{root.name}' 生成加密材质：成功 {ok}，失败 {failed}（目录 {RootDir}/{LilToonAdapter.GetModeFolder(mode)}）。");
            return ok;
        }
    }
}
