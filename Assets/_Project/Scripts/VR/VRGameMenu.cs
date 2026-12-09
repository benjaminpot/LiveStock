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

        ConnectionManager connection;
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
            // Back to Menu only makes sense while in a session; follow connection changes while open.
            if (IsOpen && backToMenuButton != null && quitButton != null && quitButton.gameObject.activeSelf
                && backToMenuButton.gameObject.activeSelf != IsConnected)
                backToMenuButton.gameObject.SetActive(IsConnected);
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
            SetActive(backToMenuButton, IsConnected);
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
        /// Ray clicks on world-space UI need a PointableCanvasModule on the active EventSystem. Only the
        /// Menu_VRClient scene has one, and it is unloaded once the client joins the Lobby/MainGame, so the
        /// in-game menu adds one (on the scene's EventSystem, or on its own EventSystem kept with the rig).
        /// </summary>
        void EnsurePointableCanvasModule()
        {
            if (FindAnyObjectByType<PointableCanvasModule>(FindObjectsInactive.Include) != null) return;
            var system = EventSystem.current;
            if (system == null)
            {
                var go = new GameObject("VR Menu EventSystem", typeof(EventSystem));
                // The rig (under its ConnectionManager) survives scene loads, so this EventSystem does too.
                go.transform.SetParent(connection != null ? connection.transform : transform, false);
                system = go.GetComponent<EventSystem>();
            }
            var module = system.gameObject.AddComponent<PointableCanvasModule>();
            // The EventSystem only runs its first active module; mouse/keyboard modules have no use on a VR client.
            foreach (var other in system.GetComponents<BaseInputModule>())
                if (other != module && other.enabled) other.enabled = false;
        }

        static void SetActive(Button button, bool active)
        {
            if (button != null) button.gameObject.SetActive(active);
        }

        void BackToMenu()
        {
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
