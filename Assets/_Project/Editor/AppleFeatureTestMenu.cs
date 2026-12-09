using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor menu for manual testing in AppleFeature_Test: temporarily points the network flow's gameplay scene at the
/// test copy of MainGame, restores it, and opens the escape gates on the Server during Play Mode.
/// </summary>
public static class AppleFeatureTestMenu
{
    public const string TestScene = "Assets/_Project/Scenes/_flow test/AppleFeature_Test.unity";
    const string Snapshot = ".tmp/AppleFeatureSettings.json";
    const string Root = "LiveStock/Apple Features/";

    public static bool UsingTestScene => File.Exists(Snapshot);

    [MenuItem(Root + "Use Test Scene (AppleFeature_Test)", priority = 1)]
    public static void UseTestScene()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new System.InvalidOperationException("Stop Play Mode first.");
        if (UsingTestScene) { Debug.Log("[AppleFeatures] Test scene is already active."); return; }
        var settings = NetworkSceneSettings.Current;
        Directory.CreateDirectory(".tmp");
        File.WriteAllText(Snapshot, Newtonsoft.Json.JsonConvert.SerializeObject(new { original = settings.MainGameScene,
            scenes = EditorBuildSettings.scenes.Select(s => new { path = s.path, enabled = s.enabled }).ToArray() }));
        // Fusion loads only enabled build scenes; an existing but unticked entry is enabled for the test.
        var scenes = EditorBuildSettings.scenes.Where(s => s.path != TestScene).ToList();
        scenes.Add(new EditorBuildSettingsScene(TestScene, true));
        EditorBuildSettings.scenes = scenes.ToArray();
        settings.MainGameScene = TestScene;
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssetIfDirty(settings);
        Debug.Log("[AppleFeatures] Load MainGame now loads AppleFeature_Test. Use 'Restore MainGame' before committing or building.");
    }

    [MenuItem(Root + "Use Test Scene (AppleFeature_Test)", true)]
    static bool CanUseTestScene() => !EditorApplication.isPlayingOrWillChangePlaymode && !UsingTestScene;

    [MenuItem(Root + "Restore MainGame", priority = 2)]
    public static void RestoreMainGame()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new System.InvalidOperationException("Stop Play Mode first.");
        if (!UsingTestScene) return;
        var snapshot = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Snapshot));
        var settings = NetworkSceneSettings.Current;
        settings.MainGameScene = (string)snapshot["original"];
        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssetIfDirty(settings);
        EditorBuildSettings.scenes = snapshot["scenes"].Select(s => new EditorBuildSettingsScene((string)s["path"], (bool)s["enabled"])).ToArray();
        File.Delete(Snapshot);
        Debug.Log("[AppleFeatures] Restored " + settings.MainGameScene);
    }

    [MenuItem(Root + "Restore MainGame", true)]
    static bool CanRestore() => !EditorApplication.isPlayingOrWillChangePlaymode && UsingTestScene;

    [MenuItem(Root + "Open Escape Gates (Server)", priority = 20)]
    public static void OpenEscapeGates()
    {
        var server = Object.FindFirstObjectByType<ServerConnectionManager>();
        var world = server != null && server.State != null ? server.State.World : null;
        if (world == null) { Debug.LogWarning("[AppleFeatures] Start the Server and load the map first."); return; }
        world.OpenEscapeGatesAsServer();
        Debug.Log("[AppleFeatures] Escape gates opened; each player's guide arrow should appear.");
    }

    [MenuItem(Root + "Open Escape Gates (Server)", true)]
    static bool CanOpenEscapeGates() => EditorApplication.isPlaying;
}
