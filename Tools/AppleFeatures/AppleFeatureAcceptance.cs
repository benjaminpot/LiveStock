using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fusion;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Headset-free checks for head-down eating, fake apples, nearby counts and the escape gate guide, using a real
/// Server and two desktop Clients in Multi-Peer. Prepare/Restore temporarily point gameplay at AppleFeature_Test.
/// </summary>
public static class AppleFeatureAcceptance
{
    const string TestScene = AppleFeatureTestMenu.TestScene;
    const string Report = ".tmp/AppleFeatureAcceptance.json";
    static readonly List<object> checks = new();

    /// <summary>Same as menu LiveStock/Apple Features/Use Test Scene.</summary>
    public static object Prepare()
    {
        if (AppleFeatureTestMenu.UsingTestScene) throw new InvalidOperationException("Run AppleFeatureAcceptance.Restore first.");
        AppleFeatureTestMenu.UseTestScene();
        return new { configuredScene = NetworkSceneSettings.Current.MainGameScene };
    }

    /// <summary>Same as menu LiveStock/Apple Features/Restore MainGame.</summary>
    public static object Restore()
    {
        AppleFeatureTestMenu.RestoreMainGame();
        return new { restored = NetworkSceneSettings.Current.MainGameScene };
    }

    static void Check(string test, bool pass, object evidence = null)
    {
        checks.Add(new { test, pass, evidence });
        File.WriteAllText(Report, Newtonsoft.Json.JsonConvert.SerializeObject(checks, Newtonsoft.Json.Formatting.Indented));
        if (!pass) throw new InvalidOperationException(test + " " + Newtonsoft.Json.JsonConvert.SerializeObject(evidence));
    }

    static async Task Wait(Func<bool> condition, string label, float seconds = 60)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition()) { if (DateTime.UtcNow > deadline) throw new TimeoutException(label); await Task.Delay(50); }
    }

    static FruitPickup[] Apples(NetworkRunner runner) => ((NetworkSceneManagerDefault)runner.SceneManager).MainRunnerScene
        .GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<FruitPickup>(true))
        .Where(a => a.Object != null && a.Object.IsValid && a.Runner == runner).OrderBy(a => a.Object.Id.Raw).ToArray();

    static FruitPickup Replica(NetworkRunner runner, FruitPickup serverApple)
        => runner.TryFindObject(serverApple.Object.Id, out var obj) ? obj.GetComponent<FruitPickup>() : null;

    static bool AppleHidden(FruitPickup apple) => apple.transform.Find("apple").GetComponent<Renderer>().forceRenderingOff;
    static bool PoopShown(FruitPickup apple) => apple.transform.Find("PoopVisual").gameObject.activeSelf;
    static bool BarShown(FruitPickup apple) => apple.transform.Find("EatProgress/Bar").gameObject.activeSelf;

    /// <summary>Moves a desktop actor or VR preview rig so its body capsule centre sits at the given point.</summary>
    static async Task Stand(ConnectionManager client, NetworkWorld world, Vector3 bodyCenter)
    {
        Transform root;
        if (client.IsDesktop)
        {
            root = client.GetComponentInChildren<DesktopTestPlayer>(true).transform;
            root.position = bodyCenter - Vector3.up;
        }
        else
        {
            root = client.GetComponent<VRClientPoseSource>().RigRoot;
            root.position += bodyCenter - client.GetComponent<PlayerGameplay>().ReadBody().Center;
        }
        await Wait(() => world.TryGetPlayer(client.Runner.LocalPlayer, out var avatar)
            && Vector3.Distance(avatar.transform.position, root.position) < .01f, "Body pose replication");
        await Task.Delay(300);
    }

    /// <summary>VR preview lowers the real head anchor; desktop uses the eat-key test hook.</summary>
    static void SetEating(ConnectionManager client, bool eating)
    {
        if (client.IsDesktop) client.Runner.GetComponent<NetworkInputSource>().ForceDesktopEat = eating;
        else client.GetComponent<VRClientPoseSource>().HeadAnchor.localRotation = eating ? Quaternion.Euler(60f, 0f, 0f) : Quaternion.identity;
    }

    static Vector3 Beside(FruitPickup apple) => apple.transform.position + new Vector3(.6f, 0f, 0f);

    static int ExpectedNearby(IEnumerable<FruitPickup> serverApples, Vector3 bodyCenter, float radius)
        => serverApples.Count(a => !a.IsCollected && !a.IsFakeOnServer
            && Vector2.Distance(new Vector2(a.transform.position.x, a.transform.position.z), new Vector2(bodyCenter.x, bodyCenter.z)) <= radius);

    public static async Task<object> Run()
    {
        checks.Clear();
        if (NetworkSceneSettings.Current.MainGameScene != TestScene) throw new InvalidOperationException("Run Prepare first.");
        var first = ConnectionManager.Clients.Single();
        Check("First Client is a headset-free VR preview", !first.IsDesktop && first.IsVRPreview);
        LocalConnectionTestTools.StartServer();
        ServerConnectionManager server = null;
        await Wait(() => { server = UnityEngine.Object.FindFirstObjectByType<ServerConnectionManager>(); return server != null && server.State != null; }, "Server startup");
        Check("First Client connects", await first.ConnectAsync(server.RoomName, server.Region));
        var second = await LocalConnectionTestTools.AddClientAsync(0);
        Check("Second Client connects", second != null);
        first.SetViewSelected(false);
        second.SetViewSelected(false);
        await Wait(() => server.State.CanLoadMap, "Lobby ready");
        server.LoadMainGame();
        await Wait(() => server.State.CanStart && first.State.Phase == LobbySessionState.SessionPhase.AwaitingStart
            && second.State.Phase == LobbySessionState.SessionPhase.AwaitingStart, "Map ready");
        var scene = ((NetworkSceneManagerDefault)server.Runner.SceneManager).MainRunnerScene;
        foreach (var spawner in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<LiveStock.Multiplayer.RandomNPCSpawner>(true)))
            spawner.Groups = Array.Empty<LiveStock.Multiplayer.RandomNPCSpawner.NPCGroup>();
        server.StartGame();
        await Wait(() => Apples(server.Runner).Length == 8 && Apples(first.Runner).Length == 8 && Apples(second.Runner).Length == 8, "Eight replicated apples");
        var world = server.State.World;
        var apples = Apples(server.Runner);

        // Fake apples: secret on the Server only.
        var fakes = apples.Where(a => a.IsFakeOnServer).ToArray();
        Check("Server assigns exactly three fake apples", fakes.Length == 3, fakes.Length);
        Check("Clients cannot identify fake apples", Apples(first.Runner).All(a => !a.IsFakeOnServer && !a.IsPoop)
            && Apples(second.Runner).All(a => !a.IsFakeOnServer && !a.IsPoop));
        var real = apples.First(a => !a.IsFakeOnServer);
        var fake = fakes.First();

        // Nearby real-apple count, computed by the Server and replicated per player.
        await Stand(first, world, Beside(real));
        var body = first.GetComponent<PlayerGameplay>().ReadBody();
        int expected = ExpectedNearby(apples, body.Center, world.NearbyAppleRadius);
        await Wait(() => first.State.World.NearbyRealAppleCountFor(first.Runner.LocalPlayer) == expected, "Nearby count replicated", 5);
        Check("Nearby real-apple count matches the Server's 2 m horizontal rule", expected >= 1,
            new { expected, radius = world.NearbyAppleRadius });
        Check("Body overlaps the original apple trigger", real.IsNearby(body));

        // Standing without lowering the head does not eat.
        await Task.Delay(800);
        Check("Upright head does not start eating", real.EatProgress == 0f && !real.IsCollected, real.EatProgress);

        var replicaFirst = Replica(first.Runner, real);
        var replicaSecond = Replica(second.Runner, real);
        SetEating(first, true);
        await Task.Delay(1500);
        float partial = replicaSecond.EatProgress;
        Check("Progress grows and replicates to another Client", partial > .3f && partial < .75f && !real.IsCollected, partial);
        Check("Progress bar shows on Clients but not on the Server (CCTV)", BarShown(replicaFirst) && BarShown(replicaSecond) && !BarShown(real));
        SetEating(first, false);
        await Task.Delay(600);
        float drained = real.EatProgress;
        Check("Interrupted progress drains gradually", drained > 0f && drained < partial, new { partial, drained });
        await Wait(() => real.EatProgress == 0f, "Progress drains to zero", 6);
        Check("Drained progress resets to zero without eating", !real.IsCollected && world.CollectedFruitCount == 0);

        SetEating(first, true);
        float started = Time.realtimeSinceStartup;
        await Wait(() => real.IsCollected, "Real apple eaten", 8);
        float duration = Time.realtimeSinceStartup - started;
        SetEating(first, false);
        Check("Real apple needs about three seconds of eating", duration > 2.6f && duration < 4.5f, duration);
        await Wait(() => first.State.World.CollectedFruitCount == 1 && second.State.World.CollectedFruitCount == 1, "Shared 1/3");
        await Wait(() => replicaFirst.IsCollected && replicaSecond.IsCollected, "Eaten state replicated");
        // Presentation is applied in OnChangedRender, which runs on the next render update after replication.
        try { await Wait(() => AppleHidden(real) && AppleHidden(replicaFirst) && AppleHidden(replicaSecond), "Apple hidden", 3); }
        catch (TimeoutException) { }
        Check("Eaten real apple hides everywhere, including the Server", AppleHidden(real) && AppleHidden(replicaFirst)
            && AppleHidden(replicaSecond) && !PoopShown(replicaSecond) && !PoopShown(real));
        await Wait(() => first.State.World.NearbyRealAppleCountFor(first.Runner.LocalPlayer)
            == ExpectedNearby(apples, first.GetComponent<PlayerGameplay>().ReadBody().Center, world.NearbyAppleRadius), "Nearby count updates", 5);
        Check("Nearby count drops after eating a real apple",
            first.State.World.NearbyRealAppleCountFor(first.Runner.LocalPlayer) == expected - 1, expected);

        // Fake apple eaten by the second player.
        await Stand(first, world, first.GetComponent<PlayerGameplay>().ReadBody().Center + Vector3.right * 30f);
        await Stand(second, world, Beside(fake));
        SetEating(second, true);
        await Wait(() => fake.IsCollected, "Fake apple eaten", 8);
        SetEating(second, false);
        var fakeFirst = Replica(first.Runner, fake);
        var fakeSecond = Replica(second.Runner, fake);
        await Wait(() => fakeFirst.IsPoop && fakeSecond.IsPoop, "Poop state replicated");
        try { await Wait(() => PoopShown(fakeFirst) && PoopShown(fakeSecond), "Poop shown", 3); }
        catch (TimeoutException) { }
        Check("Fake apple does not count toward collection", world.CollectedFruitCount == 1 && first.State.World.CollectedFruitCount == 1);
        Check("VR Clients see poop instead of the apple", PoopShown(fakeFirst) && PoopShown(fakeSecond)
            && AppleHidden(fakeFirst) && AppleHidden(fakeSecond));
        Check("Server (CCTV) still shows the apple and no poop", !AppleHidden(fake) && !PoopShown(fake));
        Check("Eaten fake apple cannot be eaten again", !fakeFirst.RayCollider.enabled && !fake.RayCollider.enabled);

        // Escape gate guide.
        second.SetViewSelected(true);
        await Stand(second, world, Beside(apples.Last(a => !a.IsCollected)));
        var guide = ((NetworkSceneManagerDefault)second.Runner.SceneManager).MainRunnerScene.GetRootGameObjects()
            .SelectMany(r => r.GetComponentsInChildren<EscapeGateGuide>(true)).Single();
        Check("Guide arrow is hidden before the gates open", guide.transform.Find("EscapeGateArrow") == null
            || !guide.transform.Find("EscapeGateArrow").gameObject.activeSelf);
        world.OpenEscapeGatesAsServer();
        await Wait(() => first.State.World.EscapeGatesOpen && second.State.World.EscapeGatesOpen, "Gate flag replicated", 5);
        await Wait(() => guide.transform.Find("EscapeGateArrow") != null && guide.transform.Find("EscapeGateArrow").gameObject.activeSelf, "Arrow shown", 5);
        await Task.Delay(500);
        var arrow = guide.transform.Find("EscapeGateArrow");
        var head = second.GetComponentInChildren<DesktopTestPlayer>(true).ViewCamera.transform;
        var nearest = EscapeGateMarker.Nearest(guide.gameObject.scene, head.position, out float gateDistance);
        Vector3 toGate = nearest.transform.position - arrow.position;
        toGate.y = 0f;
        float alignment = Vector3.Dot(arrow.forward, toGate.normalized);
        Check("Arrow points at the nearest gate marker", alignment > .98f, new { alignment, gateDistance, marker = nearest.name });
        var serverGuide = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<EscapeGateGuide>(true)).Single();
        Check("Server (CCTV) never creates the guide arrow", serverGuide.transform.Find("EscapeGateArrow") == null);

        await second.DisconnectAsync();
        await first.DisconnectAsync();
        await server.StopServerAsync();
        return new { passed = checks.Count, report = Report,
            scope = "Real Server + two desktop Clients in Editor Multi-Peer; no headset, no browser video" };
    }
}
