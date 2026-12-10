using Oculus.Interaction;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace LiveStock.VR
{
    /// <summary>
    /// In-game VR menu (Back to Menu / Quit Game) under Player_UI, shown with a short press of the
    /// left-controller Menu button. It never pauses the game or disables any player feature: the
    /// session is multiplayer. A long press of the same button stays reserved for <see cref="VRRecenterController"/>.
    /// Put this on an always-active object (Player_UI) and assign the panel, which starts hidden.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class VRGameMenu : MonoBehaviour
    {
        [Header("Input")]
        [SerializeField] OVRInput.Button menuButton = OVRInput.Button.Start;
        [SerializeField] OVRInput.Controller controller = OVRInput.Controller.LTouch;
        [SerializeField, Tooltip("Releasing within this time toggles the menu. Longer holds are left to recentering.")]
        float shortPressMax = 0.5f;

        [Header("Panel")]
        [SerializeField] GameObject panel;
        [SerializeField] TMP_Text title;
        [SerializeField] Button backToMenuButton;
        [SerializeField] Button quitButton;
        [SerializeField] Button cancelButton;
        [SerializeField] Button confirmQuitButton;

        [Header("Titles")]
        [SerializeField] string menuTitle = "MENU";
        [SerializeField] string confirmTitle = "QUIT THE GAME?";

        [Header("Pointer ray")]
        [SerializeField, Tooltip("Layer for the controller/hand ray and cursor visuals. The rig's own 'Player' layer is culled by the eye camera.")]
        string rayVisualLayer = "Default";
        [SerializeField, Min(0.1f), Tooltip("The ray is drawn all the way to the cursor, up to this length (metres).")]
        float rayVisualLength = 5f;
        [SerializeField, Range(0f, 1f), Tooltip("Label opacity of Back to Menu while it cannot be used (not connected).")]
        float disabledLabelAlpha = 0.35f;

        ConnectionManager connection;
        PointableCanvasModule module;
        EventSystem moduleSystem;
        float pressStart = -1f;
        bool quitting;

        public bool IsOpen => panel != null && panel.activeSelf;
        bool IsConnected => connection != null && connection.IsConnected;

        void Awake()
        {
            if (backToMenuButton != null) backToMenuButton.onClick.AddListener(BackToMenu);
            if (quitButton != null) quitButton.onClick.AddListener(ShowConfirm);
            if (cancelButton != null) cancelButton.onClick.AddListener(ShowMain);
            if (confirmQuitButton != null) confirmQuitButton.onClick.AddListener(Quit);
            if (panel != null) panel.SetActive(false);
            MakePanelRootCanvas();
            ShowRayVisuals();
        }

        /// <summary>
        /// GameMenu was a Canvas nested under Player_UI's Canvas. PointableCanvasModule only accepts a UI hit
        /// whose <c>rootCanvas</c> is the canvas the ray points at (FindFirstRaycastWithinCanvas), so on a nested
        /// canvas every hit was Player_UI's and got dropped: buttons never received hover or click. Moving the panel
        /// out from under Player_UI (same world pose, same rig) makes it a root canvas.
        /// </summary>
        void MakePanelRootCanvas()
        {
            if (panel == null) return;
            var panelCanvas = panel.GetComponent<Canvas>();
            if (panelCanvas == null || panel.transform.parent == null) return;
            var parentCanvas = panel.transform.parent.GetComponentInParent<Canvas>(true);
            if (parentCanvas == null) return;
            // Keep it on the rig (it follows the sheep like before), just outside every Canvas.
            Transform target = parentCanvas.transform.parent;
            while (target != null && target.GetComponentInParent<Canvas>(true) != null) target = target.parent;
            if (target == null) return; // Never detach it from the rig.
            panel.transform.SetParent(target, true);
        }

        /// <summary>
        /// The rig's ray and cursor visuals sit on the 'Player' layer, which the eye camera culls, so the
        /// player never saw where they pointed. Move them to a rendered layer and draw the ray up to the
        /// cursor; the SDK still hides it whenever the ray is not over UI (only this player's GameMenu).
        /// </summary>
        void ShowRayVisuals()
        {
            var rig = transform.parent != null ? transform.parent : transform;
            int layer = LayerMask.NameToLayer(rayVisualLayer);
            foreach (var ray in rig.GetComponentsInChildren<RayInteractorRayVisual>(true))
            {
                ray.MaxRayVisualLength = rayVisualLength;
                if (layer >= 0) SetLayer(ray.transform, layer);
            }
            if (layer < 0) return;
            foreach (var cursor in rig.GetComponentsInChildren<RayInteractorCursorVisual>(true))
                SetLayer(cursor.transform, layer);
        }

        static void SetLayer(Transform root, int layer)
        {
            foreach (var child in root.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = layer;
        }

        void Update()
        {
            if (panel == null) return;
            // The rig is reparented under its ConnectionManager in that manager's Awake.
            if (connection == null) connection = GetComponentInParent<ConnectionManager>(true);
            // In multi-peer editor tests only the selected client reacts to input.
            if (connection != null && !connection.ViewSelected) { pressStart = -1f; return; }

            if (OVRInput.GetDown(menuButton, controller)) pressStart = Time.unscaledTime;
            if (OVRInput.GetUp(menuButton, controller) && pressStart >= 0f)
            {
                if (Time.unscaledTime - pressStart <= shortPressMax) Toggle();
                pressStart = -1f;
            }
#if ENABLE_INPUT_SYSTEM
            if (connection != null && connection.IsVRPreview
                && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) Toggle();
#endif
            if (!IsOpen) return;
            // Scenes load and unload their own EventSystems; keep ray clicks routed while the menu is open.
            if (module == null || !module.isActiveAndEnabled || EventSystem.current != moduleSystem)
                EnsurePointableCanvasModule();
            // Back to Menu only works while in a session; follow connection changes while open.
            if (backToMenuButton != null && backToMenuButton.gameObject.activeSelf
                && backToMenuButton.interactable != IsConnected)
                SetBackToMenuUsable(IsConnected);
        }

        public void Toggle() { if (IsOpen) Close(); else Open(); }

        public void Open()
        {
            if (panel == null || quitting) return;
            // The panel's PointableCanvas registers with a PointableCanvasModule when it becomes active.
            EnsurePointableCanvasModule();
            ShowMain();
            panel.SetActive(true);
        }

        public void Close()
        {
            if (panel != null) panel.SetActive(false);
        }

        void ShowMain()
        {
            if (title != null) title.text = menuTitle;
            // Always shown so the layout stays balanced; greyed out in the menu scene (not connected).
            SetActive(backToMenuButton, true);
            SetBackToMenuUsable(IsConnected);
            SetActive(quitButton, true);
            SetActive(cancelButton, false);
            SetActive(confirmQuitButton, false);
        }

        void ShowConfirm()
        {
            if (title != null) title.text = confirmTitle;
            SetActive(backToMenuButton, false);
            SetActive(quitButton, false);
            SetActive(cancelButton, true);
            SetActive(confirmQuitButton, true);
        }

        /// <summary>
        /// Ray clicks on world-space UI need an enabled PointableCanvasModule on the EventSystem that is
        /// <see cref="EventSystem.current"/> (only that one updates its modules). Only Menu_VRClient has one;
        /// MainGame brings its own EventSystem and the Lobby none. The module is kept scene-scoped (created in
        /// the active scene, or on its EventSystem) so a scene change never leaves two modules alive.
        /// </summary>
        void EnsurePointableCanvasModule()
        {
            var found = FindAnyObjectByType<PointableCanvasModule>();
            bool created = false;
            if (found == null)
            {
                var system = EventSystem.current;
                if (system == null)
                    system = new GameObject("VR Menu EventSystem", typeof(EventSystem)).GetComponent<EventSystem>();
                found = system.gameObject.AddComponent<PointableCanvasModule>();
                created = true;
            }
            module = found;
            moduleSystem = module.GetComponent<EventSystem>();
            if (!module.enabled) module.enabled = true;
            if (moduleSystem != null)
            {
                // The EventSystem only runs its first active module; mouse/keyboard modules have no use on a VR client.
                foreach (var other in moduleSystem.GetComponents<BaseInputModule>())
                    if (other != module && other.enabled) other.enabled = false;
                if (EventSystem.current != moduleSystem) EventSystem.current = moduleSystem;
            }
            // A PointableCanvas registers with the module when enabled; re-register with a new module.
            if (created && IsOpen)
            {
                panel.SetActive(false);
                panel.SetActive(true);
            }
        }

        void SetBackToMenuUsable(bool usable)
        {
            if (backToMenuButton == null) return;
            backToMenuButton.interactable = usable;
            foreach (var label in backToMenuButton.GetComponentsInChildren<TMP_Text>(true))
            {
                var color = label.color;
                color.a = usable ? 1f : disabledLabelAlpha;
                label.color = color;
            }
        }

        static void SetActive(Button button, bool active)
        {
            if (button != null) button.gameObject.SetActive(active);
        }

        void BackToMenu()
        {
            if (!IsConnected) return;
            Close();
            if (connection != null) connection.ReturnToMenu();
        }

        async void Quit()
        {
            if (quitting) return;
            quitting = true;
            Close();
            // Leave the Fusion session cleanly so the server drops this player right away.
            if (connection != null)
            {
                try { await connection.DisconnectAsync(); }
                catch (System.Exception exception) { Debug.LogException(exception, this); }
            }
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
