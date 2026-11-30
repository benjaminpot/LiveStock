using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class WarningEyeController : MonoBehaviour
{
    [Header("Assign in Inspector")]
    [SerializeField] private GameObject warningPanel;
    [SerializeField] private Image eyeImage;
    [SerializeField] private TMP_Text warningText;
    [SerializeField] private TMP_Text glowText; // Optional duplicate behind warningText

    [Header("Animation")]
    [SerializeField, Min(0.05f)] private float openDuration = 0.6f;
    [SerializeField, Min(0.1f)] private float pulsePeriod = 0.8f;

    private Material runtimeEyeMaterial;
    private Coroutine animationRoutine;
    private bool detected;
    private Color textBaseColor;
    private Color glowBaseColor;

    private void Awake()
    {
        if (eyeImage != null && eyeImage.material != null)
        {
            runtimeEyeMaterial = new Material(eyeImage.material);
            eyeImage.material = runtimeEyeMaterial;
            runtimeEyeMaterial.SetFloat("_Open", 0f);
        }

        if (warningText != null) textBaseColor = warningText.color;
        if (glowText != null) glowBaseColor = glowText.color;
        if (warningPanel != null) warningPanel.SetActive(false);
    }

    // Call this whenever the surveillance camera's detection state changes.
    public void SetDetected(bool isDetected)
    {
        if (detected == isDetected) return;
        detected = isDetected;

        if (animationRoutine != null)
        {
            StopCoroutine(animationRoutine);
            animationRoutine = null;
        }

        if (!detected)
        {
            if (warningPanel != null) warningPanel.SetActive(false);
            return;
        }

        if (warningPanel != null) warningPanel.SetActive(true);
        animationRoutine = StartCoroutine(PlayWarning());
    }

    private IEnumerator PlayWarning()
    {
        if (warningText != null) SetAlpha(warningText, textBaseColor, 0f);
        if (glowText != null) SetAlpha(glowText, glowBaseColor, 0f);

        float elapsed = 0f;
        while (elapsed < openDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / openDuration);
            t = t * t * (3f - 2f * t); // Smooth open
            if (runtimeEyeMaterial != null) runtimeEyeMaterial.SetFloat("_Open", t);
            yield return null;
        }
        if (runtimeEyeMaterial != null) runtimeEyeMaterial.SetFloat("_Open", 1f);

        float phase = 0f;
        while (true)
        {
            phase += Time.unscaledDeltaTime;
            float wave = 0.5f + 0.5f * Mathf.Sin(phase * Mathf.PI * 2f / pulsePeriod);
            if (warningText != null)
                SetAlpha(warningText, textBaseColor, Mathf.Lerp(0.45f, 1f, wave));
            if (glowText != null)
                SetAlpha(glowText, glowBaseColor, Mathf.Lerp(0.12f, 0.70f, wave));
            yield return null;
        }
    }

    private static void SetAlpha(TMP_Text text, Color baseColor, float alpha)
    {
        baseColor.a = alpha;
        text.color = baseColor;
    }

    [ContextMenu("TEST - Detected ON")]
    private void TestOn() => SetDetected(true);

    [ContextMenu("TEST - Detected OFF")]
    private void TestOff() => SetDetected(false);

    private void OnDestroy()
    {
        if (runtimeEyeMaterial != null) Destroy(runtimeEyeMaterial);
    }
}
