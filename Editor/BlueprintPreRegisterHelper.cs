using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
#if OAS_VRCSDK3_AVATARS
using VRC.Core;
#endif

namespace OpenAvatarShield.Editor
{
    /// <summary>
    /// Reflection-based VRCSDK3 upload hook helper for the 2-step empty-shell blueprint pre-registration flow.
    /// Zero hard references to VRCSDK3 Editor builder assemblies so it compiles cleanly on all SDK versions.
    /// </summary>
    [InitializeOnLoad]
    internal static class BlueprintPreRegisterHelper
    {
        private static string _pendingPreUploadAvatarName;
        private static bool _hookedSdkPanel;
        private static bool _hookedUploadSuccess;

        static BlueprintPreRegisterHelper()
        {
            TryHookVrcSdkEvents();
        }

        public static void MarkEmptyShellPreUploadStarted(string avatarRootName)
        {
            _pendingPreUploadAvatarName = avatarRootName ?? string.Empty;
            TryHookVrcSdkEvents();
        }

        public static void OpenVrcSdkControlPanel()
        {
            if (!EditorApplication.ExecuteMenuItem("VRChat SDK/Show Control Panel"))
            {
                Debug.LogWarning("[OpenAvatarShield] 未能自动打开 VRChat SDK Control Panel，请在 Unity 顶部菜单手动点击 VRChat SDK -> Show Control Panel。");
            }
        }

        private static void TryHookVrcSdkEvents()
        {
            try
            {
                Type panelType = FindTypeByName("VRC.SDKBase.Editor.VRCSdkControlPanel")
                              ?? FindTypeByName("VRCSdkControlPanel");
                if (panelType == null)
                {
                    return;
                }

                if (!_hookedSdkPanel)
                {
                    EventInfo enableEvt = panelType.GetEvent("OnSdkPanelEnable", BindingFlags.Public | BindingFlags.Static);
                    if (enableEvt != null && enableEvt.EventHandlerType != null)
                    {
                        MethodInfo handler = typeof(BlueprintPreRegisterHelper).GetMethod(
                            nameof(OnSdkPanelEnabled), BindingFlags.NonPublic | BindingFlags.Static);
                        if (handler != null)
                        {
                            Delegate d = Delegate.CreateDelegate(enableEvt.EventHandlerType, handler, throwOnBindFailure: false);
                            if (d != null)
                            {
                                enableEvt.AddEventHandler(null, d);
                                _hookedSdkPanel = true;
                            }
                        }
                    }
                }

                TryHookBuilderUploadSuccess(panelType);
            }
            catch
            {
                // Reflection hook is strictly best-effort
            }
        }

        private static void OnSdkPanelEnabled(object sender, EventArgs args)
        {
            try
            {
                Type panelType = FindTypeByName("VRC.SDKBase.Editor.VRCSdkControlPanel")
                              ?? FindTypeByName("VRCSdkControlPanel");
                if (panelType != null)
                {
                    TryHookBuilderUploadSuccess(panelType);
                }
            }
            catch
            {
            }
        }

        private static void TryHookBuilderUploadSuccess(Type panelType)
        {
            if (_hookedUploadSuccess || panelType == null)
            {
                return;
            }

            Type builderApiType = FindTypeByName("VRC.SDK3A.Editor.IVRCSdkAvatarBuilderApi");
            if (builderApiType == null)
            {
                return;
            }

            MethodInfo tryGetGeneric = null;
            MethodInfo[] methods = panelType.GetMethods(BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < methods.Length; i++)
            {
                if (methods[i].Name == "TryGetBuilder" && methods[i].IsGenericMethodDefinition && methods[i].GetParameters().Length == 1)
                {
                    tryGetGeneric = methods[i];
                    break;
                }
            }
            if (tryGetGeneric == null)
            {
                return;
            }

            MethodInfo closed = tryGetGeneric.MakeGenericMethod(builderApiType);
            object[] invokeArgs = { null };
            bool ok = (bool)closed.Invoke(null, invokeArgs);
            object builder = invokeArgs[0];
            if (!ok || builder == null)
            {
                return;
            }

            EventInfo uploadEvt = builderApiType.GetEvent("OnSdkUploadSuccess")
                               ?? builder.GetType().GetEvent("OnSdkUploadSuccess");
            if (uploadEvt == null || uploadEvt.EventHandlerType == null)
            {
                return;
            }

            MethodInfo onSuccess = typeof(BlueprintPreRegisterHelper).GetMethod(
                nameof(OnSdkUploadSuccess), BindingFlags.NonPublic | BindingFlags.Static);
            if (onSuccess == null)
            {
                return;
            }

            Delegate d = Delegate.CreateDelegate(uploadEvt.EventHandlerType, onSuccess, throwOnBindFailure: false);
            if (d != null)
            {
                uploadEvt.AddEventHandler(builder, d);
                _hookedUploadSuccess = true;
            }
        }

        private static void OnSdkUploadSuccess(object sender, object target)
        {
            if (string.IsNullOrEmpty(_pendingPreUploadAvatarName))
            {
                return;
            }

            string targetName = _pendingPreUploadAvatarName;
            _pendingPreUploadAvatarName = null;

            EditorApplication.delayCall += () => NotifyEmptyShellUploadComplete(targetName);
        }

        private static void NotifyEmptyShellUploadComplete(string avatarName)
        {
            string assignedId = string.Empty;
#if OAS_VRCSDK3_AVATARS
            var managers = UnityEngine.Object.FindObjectsOfType<PipelineManager>(includeInactive: true);
            for (int i = 0; i < managers.Length; i++)
            {
                var pm = managers[i];
                if (pm == null) continue;
                if (string.Equals(pm.gameObject.name, avatarName, StringComparison.Ordinal) &&
                    XteaCipher.IsOfficialBlueprintId(pm.blueprintId))
                {
                    assignedId = pm.blueprintId.Trim();
                    EditorUtility.SetDirty(pm);
                    break;
                }
            }
#endif
            if (!string.IsNullOrEmpty(assignedId))
            {
                Debug.Log(
                    $"[OpenAvatarShield] 空壳预上传已完成！已获取官方蓝图 ID: '{assignedId}'。" +
                    "请再次点击 VRChat SDK 面板的「Build & Publish」，插件将自动使用该 avtr_ ID 加盐并加密上传完整模型！");
                EditorUtility.DisplayDialog(
                    "OpenAvatarShield · 已获取官方 avtr_ 蓝图 ID",
                    $"空壳预上传已完成！VRChat SDK 已下发官方蓝图 ID：\n\n{assignedId}\n\n" +
                    "现在请再次点击 VRChat SDK 面板的「Build & Publish」，插件将自动使用该 avtr_ ID 加盐并加密上传你的完整模型。",
                    "知道了");
            }
            else
            {
                Debug.Log(
                    "[OpenAvatarShield] 空壳预上传已完成。请确认 Avatar 的 PipelineManager 已填入 avtr_ 蓝图 ID 后，再次点击 Build & Publish 进行正式加密上传。");
            }
        }

        private static Type FindTypeByName(string fullName)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Type t = assemblies[i].GetType(fullName, throwOnError: false);
                if (t != null)
                {
                    return t;
                }
            }
            return null;
        }
    }
}
