using TMPro;
using UnityEngine;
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
