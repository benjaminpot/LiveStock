using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LiveStock.Multiplayer
{
    /// <summary>
    /// Server-only rescue panel: lists players and lets the operator teleport a stuck/fallen player to the
    /// nearest spawn point or eliminate them. Drawn with IMGUI on the server's own screen only; CCTV streams
    /// capture camera render textures, so nothing here reaches viewers, and nothing is placed in the world.
    /// Toggle with F9. Hidden by default.
    /// </summary>
    public sealed class ServerAdminPanel : MonoBehaviour
    {
        const Key ToggleKey = Key.F9;
        const float ConfirmWindowSeconds = 3f;
        const float ActionCooldownSeconds = 1f;
        const float StuckHintSeconds = 10f;

        static ServerAdminPanel instance;

        readonly List<NetworkWorld.AdminPlayerSnapshot> snapshots = new();
        readonly Dictionary<int, float> lastActionAt = new();
        bool visible;
        // Opens to the right of the 430px-wide ServerPanel so it never covers the round controls.
        Rect windowRect = new Rect(462, 16, 760, 420);
        Vector2 scroll;
        string lastResult = "";
        // Elimination needs a second click on the same player within ConfirmWindowSeconds.
        NetworkRunner confirmRunner;
        PlayerRef confirmPlayer;
        float confirmUntil;
        GUIStyle label, header, warn, button;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null || Application.isMobilePlatform) return;
            var go = new GameObject(nameof(ServerAdminPanel)) { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            instance = go.AddComponent<ServerAdminPanel>();
        }

        /// <summary>Shows or hides the panel; used by the "Player Admin" button on the server UI.</summary>
        public static void Toggle()
        {
            Bootstrap();
            if (instance != null) instance.visible = !instance.visible && HasServerRunner();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard[ToggleKey].wasPressedThisFrame && HasServerRunner())
                visible = !visible;
        }

        static bool HasServerRunner()
        {
            foreach (var runner in NetworkRunner.Instances)
                if (runner != null && runner.IsRunning && runner.IsServer) return true;
            return false;
        }

        void OnGUI()
        {
            if (!visible) return;
            if (!HasServerRunner()) { visible = false; return; }
            EnsureStyles();
            windowRect = GUILayout.Window(GetInstanceID(), windowRect, DrawWindow, "Server Admin (F9)");
        }

        void EnsureStyles()
        {
            if (label != null) return;
            label = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true };
            header = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            warn = new GUIStyle(label);
            warn.normal.textColor = new Color(1f, .45f, .35f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 14 };
        }

        void DrawWindow(int id)
        {
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.MinHeight(320));
            foreach (var runner in NetworkRunner.Instances)
            {
                if (runner == null || !runner.IsRunning || !runner.IsServer) continue;
                var world = NetworkWorld.For(runner);
                var state = LobbySessionState.For(runner);
                string room = runner.SessionInfo != null && runner.SessionInfo.IsValid ? runner.SessionInfo.Name : runner.name;
                GUILayout.Label($"房間 {room}　·　{(state != null ? state.Phase.ToString() : "-")}", header);
                if (world == null) { GUILayout.Label("（NetworkWorld 尚未就緒）", label); continue; }
                world.GetAdminSnapshots(snapshots);
                if (snapshots.Count == 0) GUILayout.Label("（沒有玩家）", label);
                foreach (var s in snapshots) DrawPlayerRow(runner, world, s);
                GUILayout.Space(8);
            }
            GUILayout.EndScrollView();
            GUILayout.Label(lastResult, label);
            GUI.DragWindow();
        }

        void DrawPlayerRow(NetworkRunner runner, NetworkWorld world, NetworkWorld.AdminPlayerSnapshot s)
        {
            string role = s.IsVR ? "VR" : "PC";
            string status = s.Eliminated ? "淘汰" : !s.HasAvatar ? "無角色" : s.Stage == 2 ? "遊戲中" : s.Stage == 1 ? "大廳" : "載入";
            var hints = new List<string>();
            if (s.BelowMap) hints.Add("掉出地圖");
            if (s.HasAvatar && s.InputActive && s.StillSeconds >= StuckHintSeconds) hints.Add($"{s.StillSeconds:0}s 未移動");
            if (s.HasAvatar && !s.InputActive) hints.Add("無輸入");
            if (s.TeleportPending) hints.Add("傳送中");

            GUILayout.BeginHorizontal();
            GUILayout.Label($"<b>#{s.Player.PlayerId}</b> {role} {status}", label, GUILayout.Width(150));
            GUILayout.Label(s.DisplayName ?? "", label, GUILayout.Width(130));
            GUILayout.Label(s.HasAvatar ? $"({s.Position.x:0.0}, {s.Position.y:0.0}, {s.Position.z:0.0})" : "-", label, GUILayout.Width(170));
            GUILayout.Label(s.NearestSpawnDistance >= 0 ? $"重生點 {s.NearestSpawnDistance:0}m" : "", label, GUILayout.Width(95));
            GUILayout.Label(s.IsVR ? $"蘋果{s.PersonalApples}{(s.Shield > 0 ? $" 盾{s.Shield}" : "")}{(s.Sprint > 0 ? $" 衝{s.Sprint}" : "")}" : "", label, GUILayout.Width(80));
            GUILayout.Label($"{s.RttMs:0}ms", label, GUILayout.Width(55));
            GUILayout.FlexibleSpace();

            bool cooling = lastActionAt.TryGetValue(ActionKey(runner, s.Player), out var at) && Time.unscaledTime - at < ActionCooldownSeconds;
            GUI.enabled = !cooling && s.HasAvatar && !s.Eliminated;
            if (GUILayout.Button("傳送重生點", button, GUILayout.Width(100)))
            {
                world.AdminTeleportToNearestSpawn(s.Player, out var result);
                Report(runner, s.Player, result);
            }
            bool canKill = !cooling && s.IsVR && s.Stage == 2 && !s.Eliminated;
            bool confirming = confirmRunner == runner && confirmPlayer == s.Player && Time.unscaledTime < confirmUntil;
            GUI.enabled = canKill;
            if (GUILayout.Button(confirming ? "確定死亡？" : "判定死亡", button, GUILayout.Width(100)))
            {
                if (confirming)
                {
                    confirmRunner = null;
                    world.AdminEliminate(s.Player, out var result);
                    Report(runner, s.Player, result);
                }
                else
                {
                    confirmRunner = runner;
                    confirmPlayer = s.Player;
                    confirmUntil = Time.unscaledTime + ConfirmWindowSeconds;
                }
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (hints.Count > 0) GUILayout.Label("　　! " + string.Join("、", hints), warn);
        }

        void Report(NetworkRunner runner, PlayerRef player, string result)
        {
            lastActionAt[ActionKey(runner, player)] = Time.unscaledTime;
            lastResult = $"#{player.PlayerId}：{result}";
        }

        static int ActionKey(NetworkRunner runner, PlayerRef player) => runner.GetInstanceID() * 397 ^ player.PlayerId;
    }
}
