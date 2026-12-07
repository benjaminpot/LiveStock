
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public class AppleLoadingAnimation : MonoBehaviour
{
    [SerializeField] private Image apple1;
    [SerializeField] private Image apple2;
    [SerializeField] private Image apple3;

    [SerializeField] private float interval = 0.4f;

    private Color activeColor = Color.white;
    private Color inactiveColor = new Color(1f, 1f, 1f, 0.2f);

    private Coroutine animateRoutine;

    private void OnEnable()
    {
        animateRoutine = StartCoroutine(AnimateApples());
    }

    // Disabling a MonoBehaviour does not stop its coroutines, so stop the pulse explicitly
    // and leave every apple fully lit for the in-game collection counter.
    private void OnDisable()
    {
        if (animateRoutine != null)
        {
            StopCoroutine(animateRoutine);
            animateRoutine = null;
        }

        foreach (Image apple in new[] { apple1, apple2, apple3 })
            if (apple != null)
                apple.color = activeColor;
    }

    private IEnumerator AnimateApples()
    {
        Image[] apples = { apple1, apple2, apple3 };

        while (true)
        {
            // 三顆蘋果依序亮起
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    apples[j].color =
                        j <= i ? activeColor : inactiveColor;
                }

                yield return new WaitForSecondsRealtime(interval);
            }

            // 三顆蘋果全部變暗
            foreach (Image apple in apples)
            {
                apple.color = inactiveColor;
            }

            // 維持 0.4 秒
            yield return new WaitForSecondsRealtime(interval);
        }
    }
}

