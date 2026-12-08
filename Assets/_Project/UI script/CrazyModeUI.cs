using System.Collections;
using UnityEngine;
using UnityEngine.Events;

public class CrazyModeUI : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] private GameObject redWarningPanel;

    [Header("Timing")]
    [Min(0f)]
    [SerializeField] private float warningDuration = 2f;

    [Header("Teammate Door Animation")]
    [SerializeField] private UnityEvent onDoorAnimationStart;

    [Header("Countdown After Door Animation")]
    [SerializeField] private CrazyModeTimer crazyModeTimer;

    private Coroutine sequenceRoutine;
    private bool waitingForDoorAnimation;
    private bool sequenceStarted;

    private void Start()
    {
        // Canvas may be activated and started in the same frame; don't hide a running sequence.
        if (!sequenceStarted && redWarningPanel != null)
            redWarningPanel.SetActive(false);
    }

    /// <summary>True once the crazy-mode countdown panel is showing.</summary>
    public bool IsCountdownVisible => crazyModeTimer != null && crazyModeTimer.IsVisible;

    /// <summary>Drives the crazy-mode countdown from the replicated round clock.</summary>
    public void SyncRemainingTime(float seconds)
    {
        if (crazyModeTimer != null)
            crazyModeTimer.SetExternalRemaining(seconds);
    }

    // Call this exactly once when the final apple is collected.
    public void ShowCrazyMode()
    {
        if (sequenceStarted)
            return;

        sequenceStarted = true;
        waitingForDoorAnimation = false;

        if (crazyModeTimer != null)
            crazyModeTimer.ResetTimer();

        sequenceRoutine = StartCoroutine(ShowWarningThenOpenDoor());
    }

    private IEnumerator ShowWarningThenOpenDoor()
    {
        if (redWarningPanel != null)
            redWarningPanel.SetActive(true);

        yield return new WaitForSecondsRealtime(warningDuration);

        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        sequenceRoutine = null;
        waitingForDoorAnimation = true;

        // Teammate handles camera movement and door animation here.
        onDoorAnimationStart?.Invoke();
    }

    // Teammate calls this AFTER the door animation and camera return finish.
    public void OnDoorAnimationFinished()
    {
        if (!waitingForDoorAnimation)
            return;

        waitingForDoorAnimation = false;

        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        if (crazyModeTimer != null)
            crazyModeTimer.StartCountdown();
        else
            Debug.LogWarning("CrazyModeUI: Assign Crazy Mode Timer in Inspector.", this);
    }

    // Call when starting a new round.
    public void ResetUI()
    {
        if (sequenceRoutine != null)
        {
            StopCoroutine(sequenceRoutine);
            sequenceRoutine = null;
        }

        waitingForDoorAnimation = false;
        sequenceStarted = false;

        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        if (crazyModeTimer != null)
            crazyModeTimer.ResetTimer();
    }

    [ContextMenu("TEST - Start Crazy Mode")]
    private void TestStart()
    {
        if (Application.isPlaying)
            ShowCrazyMode();
    }

    [ContextMenu("TEST - Door Animation Finished")]
    private void TestFinish()
    {
        if (Application.isPlaying)
            OnDoorAnimationFinished();
    }
}