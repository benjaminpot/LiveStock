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
        CopyServerConfig(dir);
        EditorUtility.RevealInFinder(bat);
    }

    /// <summary>Copies the project's server_config.yml next to the server .exe, never overwriting an edited copy.</summary>
    static void CopyServerConfig(string dir)
    {
        string source = Path.GetFullPath(LiveStock.Config.ServerConfig.FileName);
        string target = Path.Combine(dir, LiveStock.Config.ServerConfig.FileName);
        if (!File.Exists(source))
        {
            Debug.LogWarning("[LiveStockBuild] " + source + " not found; the server will use Inspector values.");
            return;
        }
        if (File.Exists(target))
        {
            Debug.Log("[LiveStockBuild] Kept existing " + target + " (delete it to get a fresh copy).");
            return;
        }
        File.Copy(source, target);
        Debug.Log("[LiveStockBuild] Copied " + target);
    }

    [MenuItem("LiveStock/Build/Open server_config.yml", priority = 21)]
    public static void OpenServerConfig()
    {
        string path = Path.GetFullPath(LiveStock.Config.ServerConfig.FileName);
        if (!File.Exists(path))
        {
            EditorUtility.DisplayDialog("LiveStock Build", path + " not found.", "OK");
            return;
        }
        EditorUtility.OpenWithDefaultApp(path);
    }

    [MenuItem("LiveStock/Build/Fix Quest XR Settings Only", priority = 20)]
    public static void FixQuestXROnly() => Done(EnsureQuestXR());

    // ------------------------------------------------------------------

    // Template for Start-Server.bat. @@EXE@@ and @@WEBAPP@@ are replaced below.
    // Keep this ASCII-only: cmd reads the file with the console code page.
    const string ServerBatTemplate =
        "@echo off\r\n" +
        "chcp 65001 >nul\r\n" +
        "cd /d \"%~dp0\"\r\n" +
        "rem ===== Fusion room settings (VR clients and web must use the same room) =====\r\n" +
        "set ROOM=LIVESTOCK-DEV\r\n" +
        "set REGION=asia\r\n" +
        "rem ===== Viewer page links (printed below and saved to viewer-links.txt) =====\r\n" +
        "rem VIEWERURL : your GitHub Pages address, ending with /   e.g. https://USER.github.io/REPO/\r\n" +
        "rem HUNTERKEY : fixed key for the hunter link. Leave empty for a new random key each start.\r\n" +
        "set VIEWERURL=\r\n" +
        "set HUNTERKEY=\r\n" +
        "rem ===== Game rules: edit server_config.yml next to this .bat =====\r\n" +
        "rem RULES overrides single values for this launch only, e.g. set RULES=-npc.count 20 -player.maxSpeed 3\r\n" +
        "set RULES=\r\n" +
        "rem ===== WebApp folder, relative to this .bat (leave as is if not used) =====\r\n" +
        "set WEBAPP=@@WEBAPP@@\r\n" +
        "set LOG=%~dp0server.log\r\n" +
        "\r\n" +
        "if exist \"%WEBAPP%\\package.json\" (\r\n" +
        "  start \"LiveStock WebApp\" cmd /k \"cd /d \"%WEBAPP%\" && npm run build && npm start\"\r\n" +
        ") else (\r\n" +
        "  echo WebApp not found at %WEBAPP%, starting Unity server only.\r\n" +
        ")\r\n" +
        "\r\n" +
        "set EXTRA= %RULES%\r\n" +
        "if defined VIEWERURL set EXTRA=%EXTRA% -viewerUrl \"%VIEWERURL%\"\r\n" +
        "if defined HUNTERKEY set EXTRA=%EXTRA% -hunterKey \"%HUNTERKEY%\"\r\n" +
        "\r\n" +
        "if exist \"%LOG%\" move /y \"%LOG%\" \"%~dp0server.prev.log\" >nul\r\n" +
        "rem The server needs a real GPU window (CCTV renders to WebRTC), so no -batchmode.\r\n" +
        "start \"\" \"@@EXE@@\" -flow-server -room \"%ROOM%\" -region \"%REGION%\" -screen-width 1280 -screen-height 720 -screen-fullscreen 0 -logFile \"%LOG%\"%EXTRA%\r\n" +
        "\r\n" +
        "echo Unity server started. Key lines from %LOG% are shown below.\r\n" +
        "echo Viewer links appear once the match reaches MainGame, and are saved to viewer-links.txt.\r\n" +
        "echo You can close this window at any time; the server keeps running.\r\n" +
        "echo.\r\n" +
        "powershell -NoProfile -ExecutionPolicy Bypass -Command \"$log='%LOG%'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; while(-not (Test-Path -LiteralPath $log)){Start-Sleep 1}; Get-Content -LiteralPath $log -Encoding UTF8 -Wait | Where-Object { $_ -match 'ViewerLinks|PhotonSignaling|Signaling:|ServerConnectionManager|ServerConfig|ServerOnly|Exception' }\"\r\n" +
        "pause\r\n";

    static string ServerBat(string exe, string webAppRel) =>
        ServerBatTemplate.Replace("@@EXE@@", exe).Replace("@@WEBAPP@@", webAppRel);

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
