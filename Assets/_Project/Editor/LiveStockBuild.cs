using System.IO;
using System.Linq;
using Fusion;
using GDC.Metaverse.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;

/// <summary>
/// Build helpers. The actual build is done from File > Build Profiles; these menus only prepare settings
/// (changing settings right before BuildPipeline.BuildPlayer triggers a recompile and the build is refused).
/// Both builds use the SAME enabled scene list: Fusion sends scene build indexes over the network.
/// The server is the Windows build started with "-flow-server" (see FlowLaunchOptions).
/// </summary>
public static class LiveStockBuild
{
    const string AndroidPackage = "com.livestock.game";
    const string TemplatePackagePrefix = "com.UnityTechnologies";

    [MenuItem("LiveStock/Build/1. Prepare Quest Client Settings", priority = 1)]
    public static void PrepareQuest()
    {
        string report = EnsureQuestXR();
        string id = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        if (string.IsNullOrEmpty(id) || id.StartsWith(TemplatePackagePrefix, System.StringComparison.OrdinalIgnoreCase))
        {
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, AndroidPackage);
            report += $"\nPackage name set to {AndroidPackage}.";
        }
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        EditorUserBuildSettings.buildAppBundle = false; // MQDH installs a plain .apk
        report += "\n" + SetSinglePeer();
        AssetDatabase.SaveAssets();
        Done(report + "\n\nNow use File > Build Profiles > Android > Build.");
    }

    [MenuItem("LiveStock/Build/2. Prepare Windows Server Settings", priority = 2)]
    public static void PrepareServer()
    {
        string report = SetSinglePeer();
        AssetDatabase.SaveAssets();
        Done(report + "\n\nNow use File > Build Profiles > Windows > Build,\nthen run 'LiveStock > Build > 3. Create Start-Server.bat'.");
    }

    [MenuItem("LiveStock/Build/3. Create Start-Server.bat...", priority = 3)]
    public static void CreateServerBat()
    {
        string dir = EditorUtility.OpenFolderPanel("Folder that contains the Windows server .exe",
            Path.GetFullPath("Builds"), "");
        if (string.IsNullOrEmpty(dir)) return;
        string exe = Directory.GetFiles(dir, "*.exe")
            .Select(Path.GetFileName)
            .FirstOrDefault(f => !f.StartsWith("UnityCrashHandler", System.StringComparison.OrdinalIgnoreCase));
        if (exe == null)
        {
            EditorUtility.DisplayDialog("LiveStock Build", "No game .exe found in that folder. Build the Windows server first.", "OK");
            return;
        }
        string bat = Path.Combine(dir, "Start-Server.bat");
        File.WriteAllText(bat, ServerBat(exe, RelativeWebApp(dir)));
        Debug.Log("[LiveStockBuild] Wrote " + bat);
        EditorUtility.RevealInFinder(bat);
    }

    [MenuItem("LiveStock/Build/Fix Quest XR Settings Only", priority = 20)]
    public static void FixQuestXROnly() => Done(EnsureQuestXR());

    // ------------------------------------------------------------------

    static string ServerBat(string exe, string webAppRel) =>
        "@echo off\r\n" +
        "cd /d \"%~dp0\"\r\n" +
        "rem ===== Fusion room settings (VR clients and web must use the same room) =====\r\n" +
        "set ROOM=LIVESTOCK-DEV\r\n" +
        "set REGION=asia\r\n" +
        "rem ===== WebApp folder, relative to this .bat (leave as is if not used) =====\r\n" +
        $"set WEBAPP={webAppRel}\r\n" +
        "\r\n" +
        "if exist \"%WEBAPP%\\package.json\" (\r\n" +
        "  start \"LiveStock WebApp\" cmd /k \"cd /d \"%WEBAPP%\" && npm run build && npm start\"\r\n" +
        ") else (\r\n" +
        "  echo WebApp not found at %WEBAPP%, starting Unity server only.\r\n" +
        ")\r\n" +
        // The server needs a real GPU window (CCTV renders to WebRTC), so no -batchmode.
        $"start \"\" \"{exe}\" -flow-server -room \"%ROOM%\" -region \"%REGION%\" -screen-width 1280 -screen-height 720 -screen-fullscreen 0\r\n";

    static string RelativeWebApp(string batDir)
    {
        string webApp = Path.GetFullPath("WebApp");
        string rel = Path.GetRelativePath(batDir, webApp);
        // Different drive -> absolute path is returned; that is fine.
        return rel.Replace('/', '\\');
    }

    static string SetSinglePeer()
    {
        if (PeerModeTools.Current == NetworkProjectConfig.PeerModes.Single) return "Fusion Peer Mode already Single.";
        PeerModeTools.SetPeerMode(NetworkProjectConfig.PeerModes.Single);
        return "Fusion Peer Mode set to Single (switch back with GDC_METAVERSE > Peer Mode > Multiple for Editor tests).";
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
        if (!general.InitManagerOnStart)
        {
            general.InitManagerOnStart = true;
            EditorUtility.SetDirty(general);
        }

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

    static void Done(string message)
    {
        Debug.Log("[LiveStockBuild] " + message);
        EditorUtility.DisplayDialog("LiveStock Build", message, "OK");
    }
}
