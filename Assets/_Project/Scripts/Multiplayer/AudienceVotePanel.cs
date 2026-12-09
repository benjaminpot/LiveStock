using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LiveStock.Multiplayer
{
    /// <summary>
    /// Server-only audience vote controls: pick which event to put to the vote, launch it, and choose whether
    /// the system may also launch votes on its own (off by default) and which events it may pick.
    /// Drawn with IMGUI on the server's own screen; CCTV streams camera textures, so viewers never see it.
    /// Shown while a server is running; F10 hides or shows it.
    /// </summary>
    public sealed class AudienceVotePanel : MonoBehaviour
    {
        const Key ToggleKey = Key.F10;

        static AudienceVotePanel instance;

        bool visible = true;
        // Below the ServerPanel (430px wide) so it never covers the round controls.
        Rect windowRect = new Rect(16, 330, 420, 10);
        string lastResult = "";
        GUIStyle label, header, warn, button, toggle;
        string[] kindLabels;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (instance != null || Application.isMobilePlatform) return;
            var go = new GameObject(nameof(AudienceVotePanel)) { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            instance = go.AddComponent<AudienceVotePanel>();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard[ToggleKey].wasPressedThisFrame) visible = !visible;
        }

        static NetworkRunner ServerRunner()
        {
            foreach (var runner in NetworkRunner.Instances)
                if (runner != null && runner.IsRunning && runner.IsServer) return runner;
            return null;
        }

        void OnGUI()
        {
            if (!visible) return;
            var runner = ServerRunner();
            if (runner == null) return;
            EnsureStyles();
            windowRect = GUILayout.Window(GetInstanceID(), windowRect, id => DrawWindow(runner), "觀眾投票 (F10)",
                GUILayout.Width(420));
        }

        void EnsureStyles()
        {
            if (label != null) return;
            label = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true, wordWrap = true };
            header = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            warn = new GUIStyle(label);
            warn.normal.textColor = new Color(1f, .45f, .35f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 14 };
            toggle = new GUIStyle(GUI.skin.toggle) { fontSize = 14 };
            var kinds = CCTVAudienceVote.AllKinds;
            kindLabels = new string[kinds.Length];
            for (int i = 0; i < kinds.Length; i++) kindLabels[i] = CCTVAudienceVote.KindLabel(kinds[i]);
        }

        void DrawWindow(NetworkRunner runner)
        {
            var state = LobbySessionState.For(runner);
            var world = state != null ? state.World : null;
            var cctv = world != null ? world.CctvSource : null;
            bool running = state != null && state.Phase == LobbySessionState.SessionPhase.Running;
            bool canAddApple = world != null && world.CanAddAudienceApple;

            if (!running || cctv == null) GUILayout.Label("遊戲開始後才能發起投票。", label);
            else if (cctv.IsAudienceVoteOpen && cctv.IsAudienceChoiceVote)
                GUILayout.Label($"投票中：<b>觀眾選擇隨機事件</b>　剩 {cctv.AudienceVoteSecondsLeft} 秒", label);
            else if (cctv.IsAudienceVoteOpen)
                GUILayout.Label($"投票中：<b>{CCTVAudienceVote.KindLabel(cctv.AudienceVoteKind)}</b>　剩 {cctv.AudienceVoteSecondsLeft} 秒", label);
            else GUILayout.Label("目前沒有進行中的投票。", label);

            GUILayout.Space(4);
            GUILayout.Label("發起的事件", header);
            var kinds = CCTVAudienceVote.AllKinds;
            int selected = System.Array.IndexOf(kinds, AudienceVoteSettings.SelectedKind);
            int picked = GUILayout.SelectionGrid(Mathf.Max(0, selected), kindLabels, 2, button);
            AudienceVoteSettings.SelectedKind = kinds[picked];
            bool selectedRunnable = AudienceVoteSettings.CanRun(AudienceVoteSettings.SelectedKind, canAddApple);
            if (running && !selectedRunnable) GUILayout.Label("這張地圖目前無法追加蘋果。", warn);

            GUI.enabled = running && cctv != null && cctv.CanLaunchAudienceVote && selectedRunnable;
            if (GUILayout.Button("發起投票", button, GUILayout.Height(30)))
                lastResult = cctv.TryLaunchAudienceVote(world, AudienceVoteSettings.SelectedKind)
                    ? $"已發起：{CCTVAudienceVote.KindLabel(AudienceVoteSettings.SelectedKind)}"
                    : "無法發起投票（可能已有投票進行中）。";
            GUI.enabled = true;

            GUILayout.Space(6);
            GUILayout.Label("讓觀眾選隨機事件（多選一，最高票的事件發生；平手或沒人投則隨機）", header);
            var choiceKinds = CCTVViewSwitcher.RunnableKinds(world);
            if (running && choiceKinds.Count < 2) GUILayout.Label("目前可用的事件不到兩個，無法發起多選投票。", warn);
            GUI.enabled = running && cctv != null && cctv.CanLaunchAudienceVote && choiceKinds.Count >= 2;
            if (GUILayout.Button("發起選事件投票", button, GUILayout.Height(30)))
                lastResult = cctv.TryLaunchChoiceVote(world)
                    ? $"已發起選事件投票（{choiceKinds.Count} 個選項）"
                    : "無法發起投票（可能已有投票進行中）。";
            GUI.enabled = true;

            GUILayout.Space(6);
            AudienceVoteSettings.AutoEnabled = GUILayout.Toggle(AudienceVoteSettings.AutoEnabled,
                " 系統自動發起投票（每輪間隔隨機挑選下面勾選的事件）", toggle);
            if (AudienceVoteSettings.AutoEnabled)
            {
                for (int i = 0; i < kinds.Length; i++)
                {
                    bool on = AudienceVoteSettings.AutoKinds.Contains(kinds[i]);
                    bool next = GUILayout.Toggle(on, "　　" + kindLabels[i], toggle);
                    if (next == on) continue;
                    if (next) AudienceVoteSettings.AutoKinds.Add(kinds[i]);
                    else AudienceVoteSettings.AutoKinds.Remove(kinds[i]);
                }
                if (AudienceVoteSettings.AutoKinds.Count == 0) GUILayout.Label("沒有勾選任何事件，系統不會自動發起。", warn);
            }

            if (!string.IsNullOrEmpty(lastResult)) GUILayout.Label(lastResult, label);
            GUI.DragWindow();
        }
    }
}
