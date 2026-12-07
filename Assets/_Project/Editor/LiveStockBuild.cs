using System;
using System.IO;
using System.Linq;
using Fusion;
using GDC.Metaverse.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;

/// <summary>
/// One-click builds for the two LiveStock executables.
/// Both use the SAME enabled scene list (Fusion sends scene build indexes over the network, so the
/// order must match). The server is the Windows build started with "-flow-server" (see FlowLaunchOptions).
/// </summary>
public static class LiveStockBuild
{
    const string QuestOutput = "Builds/Quest/LiveStock.apk";
    const string ServerOutput = "Builds/Server/LiveStockServer.exe";
    const string AndroidPackage = "com.livestock.game";
    const string TemplatePackagePrefix = "com.UnityTechnologies";

    [MenuItem("LiveStock/Build/Quest Client (APK)")]
    public static void BuildQuestClient() => BuildQuest(false);

    [MenuItem("LiveStock/Build/Quest Client (APK, Development)")]
    public static void BuildQuestClientDev() => BuildQuest(true);

    [MenuItem("LiveStock/Build/Windows Server")]
    public static void BuildWindowsServer() => BuildServer(false);

    [MenuItem("LiveStock/Build/Windows Server (Development)")]
    public static void BuildWindowsServerDev() => BuildServer(true);

    [MenuItem("LiveStock/Build/Fix Quest XR Settings Only")]
    public static void FixQuestXROnly() => Debug.Log("[LiveStockBuild] " + EnsureQuestXR());

    // ------------------------------------------------------------------ Quest client
    static void BuildQuest(bool development)
    {
        if (!Preflight()) return;
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
        {
            EditorUserBuildSettings.SwitchActiveBuildTarget(NamedBuildTarget.Android, BuildTarget.Android);
            EditorUtility.DisplayDialog("LiveStock Build",
                "Switched the platform to Android.\nWait for the import to finish, then run the same menu again.", "OK");
            return;
        }

        string xr = EnsureQuestXR();
        string id = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        if (string.IsNullOrEmpty(id) || id.StartsWith(TemplatePackagePrefix, StringComparison.OrdinalIgnoreCase))
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, AndroidPackage);
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        EditorUserBuildSettings.buildAppBundle = false; // MQDH installs a plain .apk
        EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ASTC;
        AssetDatabase.SaveAssets();

        Run(BuildTarget.Android, QuestOutput, development, null, xr);
    }

    /// <summary>Makes sure OpenXR + Meta Quest Support are on for Android. Returns a short report.</summary>
    static string EnsureQuestXR()
    {
        var general = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
        if (general == null || general.AssignedSettings == null)
            return "XR settings for Android missing: tick OpenXR in Project Settings > XR Plug-in Management > Android once.";

        var notes = "";
        const string loaderType = "UnityEngine.XR.OpenXR.OpenXRLoader";
        bool hasLoader = general.AssignedSettings.activeLoaders.Any(l => l != null && l.GetType().FullName == loaderType);
        if (!hasLoader)
        {
            bool ok = XRPackageMetadataStore.AssignLoader(general.AssignedSettings, loaderType, BuildTargetGroup.Android);
            notes += ok ? "Enabled OpenXR loader for Android. " : "FAILED to enable OpenXR loader. ";
        }
        general.InitManagerOnStart = true;
        EditorUtility.SetDirty(general);

        var quest = FeatureHelpers.GetFeatureWithIdForBuildTarget(BuildTargetGroup.Android, "com.unity.openxr.feature.metaquest");
        if (quest != null && !quest.enabled)
        {
            quest.enabled = true;
            EditorUtility.SetDirty(quest);
            notes += "Enabled Meta Quest Support feature. ";
        }
        AssetDatabase.SaveAssets();
        return notes.Length == 0 ? "Quest XR settings already OK." : notes.Trim();
    }

    // ------------------------------------------------------------------ Windows server
    static void BuildServer(bool development)
    {
        if (!Preflight()) return;
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
        {
            EditorUserBuildSettings.SwitchActiveBuildTarget(NamedBuildTarget.Standalone, BuildTarget.StandaloneWindows64);
            EditorUtility.DisplayDialog("LiveStock Build",
                "Switched the platform to Windows.\nWait for the import to finish, then run the same menu again.", "OK");
            return;
        }
        Run(BuildTarget.StandaloneWindows64, ServerOutput, development, dir =>
        {
            // The server needs a real GPU window (CCTV renders to WebRTC), so no -batchmode.
            File.WriteAllText(Path.Combine(dir, "Start-Server.bat"),
                "@echo off\r\ncd /d \"%~dp0\"\r\n" +
                "rem ===== Edit these two lines to change the Fusion room (VR clients must use the same values) =====\r\n" +
                "set ROOM=LIVESTOCK-DEV\r\n" +
                "set REGION=asia\r\n" +
                // Start the Node WebApp in its own window when it is next to the project (Builds\\Server -> ..\\..\\WebApp).
                "if exist \"..\\..\\WebApp\\package.json\" (\r\n" +
                "  start \"LiveStock WebApp\" cmd /k \"cd /d ..\\..\\WebApp && npm run build && npm start\"\r\n" +
                ") else (\r\n" +
                "  echo WebApp folder not found, starting Unity server only.\r\n" +
                ")\r\n" +
                "start \"\" \"LiveStockServer.exe\" -flow-server -room \"%ROOM%\" -region \"%REGION%\" -screen-width 1280 -screen-height 720 -screen-fullscreen 0\r\n");
        }, "");
    }

    // ------------------------------------------------------------------ shared
    static bool Preflight()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { EditorUtility.DisplayDialog("LiveStock Build", "Stop Play Mode before building.", "OK"); return false; }
        if (!EditorSceneManagerSave()) return false;
        if (EditorBuildSettings.scenes.Count(s => s.enabled) == 0)
        { EditorUtility.DisplayDialog("LiveStock Build", "No enabled scenes in Build Profiles.", "OK"); return false; }
        return true;
    }

    static bool EditorSceneManagerSave()
        => UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();

    static void Run(BuildTarget target, string output, bool development, Action<string> afterBuild, string prefaceNote)
    {
        var previousMode = PeerModeTools.Current;
        try
        {
            // Multi-peer is an Editor-only testing mode; a real build must be Single.
            PeerModeTools.SetPeerMode(NetworkProjectConfig.PeerModes.Single);
            string dir = Path.GetDirectoryName(output);
            Directory.CreateDirectory(dir);
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = output,
                target = target,
                options = development ? BuildOptions.Development : BuildOptions.None
            });
            var summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                Debug.LogError($"[LiveStockBuild] {target} build {summary.result}, errors: {summary.totalErrors}");
                EditorUtility.DisplayDialog("LiveStock Build", $"{target} build FAILED. See the Console.", "OK");
                return;
            }
            afterBuild?.Invoke(dir);
            string msg = $"{target} build OK ({summary.totalSize / 1048576} MB, {summary.totalTime.TotalSeconds:0}s)\n{Path.GetFullPath(output)}";
            if (!string.IsNullOrEmpty(prefaceNote)) msg += "\n" + prefaceNote;
            Debug.Log("[LiveStockBuild] " + msg);
            EditorUtility.RevealInFinder(output);
        }
        finally { PeerModeTools.SetPeerMode(previousMode); }
    }
}
