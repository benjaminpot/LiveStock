using System.Collections;
using UnityEngine;
using UnityEngine.Events;

public class CrazyModeUI : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] private GameObject redWarningPanel;
    [SerializeField] private GameObject greenExitPanel;

    [Header("Timing")]
    [SerializeField] private float warningDuration = 2f;

    [Header("Teammate Door Animation")]
    [SerializeField] private UnityEvent onDoorAnimationStart;

    private Coroutine sequenceRoutine;
    private bool doorAnimationPlaying = false;

    private void Start()
    {
        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        if (greenExitPanel != null)
            greenExitPanel.SetActive(false);
    }

    // 吃完最後一顆蘋果時呼叫
    public void ShowCrazyMode()
    {
        if (sequenceRoutine != null)
            StopCoroutine(sequenceRoutine);

        doorAnimationPlaying = false;

        sequenceRoutine = StartCoroutine(CrazyModeSequence());
    }

    private IEnumerator CrazyModeSequence()
    {
        // 1. 顯示紅色警報
        if (greenExitPanel != null)
            greenExitPanel.SetActive(false);

        if (redWarningPanel != null)
            redWarningPanel.SetActive(true);

        // 2. 紅色警報顯示 2 秒
        yield return new WaitForSecondsRealtime(warningDuration);

        // 3. 隱藏紅色警報
        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        sequenceRoutine = null;
        doorAnimationPlaying = true;

        // 4. 通知組員的大門動畫開始
        onDoorAnimationStart?.Invoke();
    }

    // 由組員在大門動畫結束、鏡頭回到玩家後呼叫
    public void OnDoorAnimationFinished()
    {
        if (!doorAnimationPlaying)
            return;

        doorAnimationPlaying = false;

        // 5. 顯示綠色出口資訊
        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        if (greenExitPanel != null)
            greenExitPanel.SetActive(true);
    }

    // 重新開始遊戲時可呼叫
    public void ResetUI()
    {
        if (sequenceRoutine != null)
        {
            StopCoroutine(sequenceRoutine);
            sequenceRoutine = null;
        }

        doorAnimationPlaying = false;

        if (redWarningPanel != null)
            redWarningPanel.SetActive(false);

        if (greenExitPanel != null)
            greenExitPanel.SetActive(false);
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
