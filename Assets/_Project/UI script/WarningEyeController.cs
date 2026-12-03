using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class WarningEyeController : MonoBehaviour
{
    [Header("Assign in Inspector")]
    [SerializeField] private GameObject warningPanel;
    [SerializeField] private Image eyeImage;
    [SerializeField] private TMP_Text warningText;
    [SerializeField] private TMP_Text glowText;

    [Header("Animation")]
    [SerializeField] private float openDuration = 3f;
    [SerializeField] private float pulsePeriod = 0.8f;

    private Material eyeMaterial;
    private Color originalTextColor;
    private Color originalGlowColor;

    private bool detected = false;
    private float openTimer = 0f;
    private float pulseTimer = 0f;

    private void Awake()
    {
        // 建立獨立材質，避免修改原始 Material
        if (eyeImage != null && eyeImage.material != null)
        {
            eyeMaterial = new Material(eyeImage.material);
            eyeImage.material = eyeMaterial;

            // 一開始完全閉眼
            eyeMaterial.SetFloat("_Open", 0f);
        }

        if (warningText != null)
            originalTextColor = warningText.color;

        if (glowText != null)
            originalGlowColor = glowText.color;

        detected = false;

        if (warningPanel != null)
            warningPanel.SetActive(false);
    }

    private void Update()
    {
        if (!detected)
            return;

        // 眼睛逐漸張開
        if (openTimer < openDuration)
        {
            openTimer += Time.unscaledDeltaTime;

            float t = Mathf.Clamp01(
                openTimer / Mathf.Max(0.01f, openDuration)
            );

            // 平滑動畫
            t = Mathf.SmoothStep(0f, 1f, t);

            if (eyeMaterial != null)
                eyeMaterial.SetFloat("_Open", t);

            return;
        }

        // 眼睛完全張開
        if (eyeMaterial != null)
            eyeMaterial.SetFloat("_Open", 1f);

        // 警告文字持續閃爍
        pulseTimer += Time.unscaledDeltaTime;

        float wave = 0.5f + 0.5f * Mathf.Sin(
            pulseTimer * Mathf.PI * 2f /
            Mathf.Max(0.1f, pulsePeriod)
        );

        if (warningText != null)
        {
            Color c = originalTextColor;
            c.a = Mathf.Lerp(0.4f, 1f, wave);
            warningText.color = c;
        }

        if (glowText != null)
        {
            Color c = originalGlowColor;
            c.a = Mathf.Lerp(0.15f, 0.8f, wave);
            glowText.color = c;
        }
    }

    public void SetDetected(bool isDetected)
    {
        detected = isDetected;

        // 每次呼叫都重新設定動畫
        openTimer = 0f;
        pulseTimer = 0f;

        if (eyeMaterial != null)
            eyeMaterial.SetFloat("_Open", 0f);

        if (warningText != null)
        {
            Color c = originalTextColor;
            c.a = 0f;
            warningText.color = c;
        }

        if (glowText != null)
        {
            Color c = originalGlowColor;
            c.a = 0f;
            glowText.color = c;
        }

        if (warningPanel != null)
            warningPanel.SetActive(isDetected);
    }

    [ContextMenu("TEST - Detected ON")]
    private void TestOn()
    {
        if (Application.isPlaying)
            SetDetected(true);
        else
            Debug.LogWarning("請先按 Unity Play 再測試動畫");
    }

    [ContextMenu("TEST - Detected OFF")]
    private void TestOff()
    {
        if (Application.isPlaying)
            SetDetected(false);
    }

    private void OnDestroy()
    {
        if (eyeMaterial != null)
            Destroy(eyeMaterial);
    }
}
