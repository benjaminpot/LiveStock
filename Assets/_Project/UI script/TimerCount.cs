using UnityEngine;
using UnityEngine.Events;
using TMPro;

public class CrazyModeTimer : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] private GameObject countdownPanel;
    [SerializeField] private TMP_Text timerText;

    [Header("Timer")]
    [SerializeField] private float countdownDuration = 30f;

    [Header("When Time Runs Out")]
    [SerializeField] private UnityEvent onTimerFinished;

    private float remainingTime;
    private bool isCounting = false;
    private bool externallyDriven;

    /// <summary>True while the countdown panel is on screen.</summary>
    public bool IsVisible => countdownPanel != null ? countdownPanel.activeInHierarchy : isCounting;

    /// <summary>
    /// Shows a time owned by someone else (the replicated round clock) instead of the local
    /// countdownDuration, so this panel and the HUD clock never disagree.
    /// </summary>
    public void SetExternalRemaining(float seconds)
    {
        externallyDriven = true;
        remainingTime = Mathf.Max(0f, seconds);
        if (isCounting) UpdateTimerText();
    }

    private void Start()
    {
        if (isCounting) return;
        ResetTimer();
    }

    private void Update()
    {
        if (!isCounting || externallyDriven)
            return;

        remainingTime -= Time.deltaTime;
        remainingTime = Mathf.Max(0f, remainingTime);

        UpdateTimerText();

        if (remainingTime <= 0f)
        {
            isCounting = false;
            onTimerFinished?.Invoke();
        }
    }

    public void StartCountdown()
    {
        if (!externallyDriven)
            remainingTime = countdownDuration;
        isCounting = true;

        if (countdownPanel != null)
            countdownPanel.SetActive(true);

        UpdateTimerText();
    }

    public void StopCountdown()
    {
        isCounting = false;
    }

    public void ResetTimer()
    {
        isCounting = false;
        externallyDriven = false;
        remainingTime = countdownDuration;

        UpdateTimerText();

        if (countdownPanel != null)
            countdownPanel.SetActive(false);
    }

    private void UpdateTimerText()
    {
        if (timerText == null)
            return;

        int totalSeconds = Mathf.CeilToInt(remainingTime);
        int minutes = totalSeconds / 60;
        int seconds = totalSeconds % 60;

        timerText.text = $"{minutes:00}:{seconds:00}";
    }

    [ContextMenu("TEST - Start Countdown")]
    private void TestStart()
    {
        if (Application.isPlaying)
            StartCountdown();
    }

    [ContextMenu("TEST - Reset Countdown")]
    private void TestReset()
    {
        if (Application.isPlaying)
            ResetTimer();
    }
}
