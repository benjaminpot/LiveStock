using UnityEngine;
using UnityEngine.UI;

public sealed partial class VRSpectatorController
{
    [Header("Death red overlay")]
    [SerializeField] Color overlayColor = new Color(208f / 255f, 0f, 0f, 1f);
    [SerializeField, Range(0f, 1f)] float maxOverlayAlpha = 0.6f;
    [SerializeField, Min(0f)] float redFadeInDuration = 0.1f;
    [SerializeField, Min(0f)] float redHoldDuration = 0.2f;
    [SerializeField, Min(0f)] float redFadeOutDuration = 0.5f;
    [Header("Local lose camera rise")]
    [SerializeField, Min(0f)] float riseStartDelay = 0.4f;
    [SerializeField, Min(0f)] float riseHeight = 1.5f;
    [SerializeField, Min(0f)] float riseDuration = 2.1f;
    [SerializeField] AnimationCurve riseAnimationCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
    [Header("Death and lose UI timing")]
    [SerializeField, Min(0f)] float deathUIShowDelay = 0.3f;
    [SerializeField, Min(0f)] float deathUIFadeDuration = 0.2f;
    [SerializeField, Min(0f)] float loseUIShowDelay = 1.8f;
    [SerializeField, Min(0f)] float loseUIFadeDuration = 0.6f;

    CanvasGroup deathFade, resultFade;
    Image redOverlay, resultVeil;
    GameObject redOverlayRoot;
    float redStartedAt = -1f, deathStartedAt = -1f, loseStartedAt;
    bool losePresentationActive, deathAudioPlayed;
    Transform riseRoot;
    Vector3 riseStartPosition, lastRisePosition;
    bool riseOffsetApplied, ownDeathBodyRevealed;
    readonly System.Collections.Generic.Dictionary<Renderer, bool> ownDeathBodyVisibility = new();

    void PlayDeathAudioOnce()
    {
        if (deathAudioPlayed) return;
        deathAudioPlayed = true;
        PlayDeathAudio();
    }

    void BeginIndividualDeathPresentation()
    {
        deathStartedAt = Time.unscaledTime;
        if (deathFade != null) deathFade.alpha = 0f;
        PlayDeathAudioOnce();
        StartRedOverlay();
    }

    void BeginLosePresentation(bool lethalHit, bool wasPlaying)
    {
        deathStartedAt = -1f;
        loseStartedAt = Time.unscaledTime;
        losePresentationActive = true;
        if (resultFade != null) resultFade.alpha = 0f;
        if (resultVeil != null) resultVeil.color = new Color(0f, 0f, 0f, 0.35f);
        // The local rig parent moves; the tracked camera and its rotation remain owned by XR.
        riseRoot = poseSource != null ? poseSource.RigRoot : null;
        if (riseRoot == null && owner.LocalVRRig != null) riseRoot = owner.LocalVRRig.transform;
        if (riseRoot != null) riseStartPosition = lastRisePosition = riseRoot.position;
        riseOffsetApplied = false;
        if (lethalHit)
        {
            // Existing dead/spectating clients see the final hit's red pulse without a second death sound.
            if (wasPlaying) PlayDeathAudioOnce();
            StartRedOverlay();
        }
        else StopRedOverlay();
    }

    void StartRedOverlay()
    {
        // A local death and the round-end observation can arrive during the same pulse.
        if (redStartedAt >= 0f) return;
        EnsureRedOverlay();
        if (redOverlay == null) return;
        redStartedAt = Time.unscaledTime;
        redOverlayRoot.SetActive(true);
        redOverlay.color = new Color(overlayColor.r, overlayColor.g, overlayColor.b, 0f);
    }

    void EnsureRedOverlay()
    {
        if (redOverlay != null) return;
        // Use the same eye attachment as the existing binocular world-space death UI.
        if (overlay == null || overlay.transform.parent == null) return;
        Transform eye = overlay.transform.parent;
        var camera = eye.GetComponent<Camera>();
        redOverlayRoot = new GameObject("VR Death Red Overlay", typeof(RectTransform), typeof(Canvas));
        redOverlayRoot.layer = 5;
        redOverlayRoot.transform.SetParent(eye, false);
        float distance = camera != null ? Mathf.Max(0.08f, camera.nearClipPlane + 0.02f) : 0.25f;
        redOverlayRoot.transform.localPosition = Vector3.forward * distance;
        redOverlayRoot.transform.localRotation = Quaternion.identity;
        redOverlayRoot.transform.localScale = Vector3.one * 0.001f;
        redOverlayRoot.GetComponent<RectTransform>().sizeDelta = new Vector2(10000f, 10000f);
        var canvas = redOverlayRoot.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = camera;
        canvas.sortingOrder = 1000;
        redOverlay = CreateImage(redOverlayRoot.transform, "Red Veil", new Vector2(10000f, 10000f),
            Vector2.zero, new Color(overlayColor.r, overlayColor.g, overlayColor.b, 0f));
        redOverlay.gameObject.layer = 5;
        redOverlay.raycastTarget = false;
        redOverlayRoot.SetActive(false);
    }

    void TickLocalPresentation()
    {
        try
        {
            TickRedOverlay();
            if (state == SpectatorState.DeathPrompt && deathStartedAt >= 0f)
            {
                float elapsed = Time.unscaledTime - deathStartedAt;
                if (elapsed >= deathUIShowDelay)
                {
                    if (deathPanel != null) deathPanel.SetActive(true);
                    if (deathFade != null) deathFade.alpha = Fade(elapsed - deathUIShowDelay, deathUIFadeDuration);
                }
            }
            if (!losePresentationActive) return;
            float time = Time.unscaledTime - loseStartedAt;
            if (time >= riseStartDelay) RevealExistingDeathBody();
            if (riseRoot != null && time >= riseStartDelay)
            {
                float progress = Fade(time - riseStartDelay, riseDuration);
                float eased = riseAnimationCurve != null && riseAnimationCurve.length > 0
                    ? Mathf.Clamp01(riseAnimationCurve.Evaluate(progress)) : Mathf.SmoothStep(0f, 1f, progress);
                riseRoot.position = riseStartPosition + Vector3.up * (Mathf.Max(0f, riseHeight) * eased);
                lastRisePosition = riseRoot.position;
                riseOffsetApplied = true;
            }
            if (time >= loseUIShowDelay)
            {
                if (resultPanel != null) resultPanel.SetActive(true);
                if (resultFade != null) resultFade.alpha = Fade(time - loseUIShowDelay, loseUIFadeDuration);
            }
            if (time >= Mathf.Max(riseStartDelay + riseDuration, loseUIShowDelay + loseUIFadeDuration))
                losePresentationActive = false;
        }
        catch (System.Exception exception)
        {
            // Presentation failure cannot leave a connected player waiting forever for the result UI.
            Debug.LogException(exception, this);
            ResetLocalPresentation();
            if (state == SpectatorState.Result && resultPanel != null) resultPanel.SetActive(true);
            else if (state == SpectatorState.DeathPrompt && deathPanel != null) deathPanel.SetActive(true);
        }
    }

    void RevealExistingDeathBody()
    {
        if (ownDeathBodyRevealed) return;
        var avatar = VRNetworkAvatar.LocalFor(owner.Runner);
        if (avatar == null || !avatar.IsDying) return;
        foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
        {
            ownDeathBodyVisibility[renderer] = renderer.forceRenderingOff;
            renderer.forceRenderingOff = false;
        }
        ownDeathBodyRevealed = true;
    }

    static float Fade(float elapsed, float duration) => duration <= 0f ? 1f : Mathf.Clamp01(elapsed / duration);

    void TickRedOverlay()
    {
        if (redStartedAt < 0f || redOverlay == null) return;
        float time = Time.unscaledTime - redStartedAt;
        float alpha;
        if (time < redFadeInDuration) alpha = Fade(time, redFadeInDuration);
        else if (time < redFadeInDuration + redHoldDuration) alpha = 1f;
        else alpha = 1f - Fade(time - redFadeInDuration - redHoldDuration, redFadeOutDuration);
        redOverlay.color = new Color(overlayColor.r, overlayColor.g, overlayColor.b,
            Mathf.Clamp01(maxOverlayAlpha) * alpha);
        if (time >= redFadeInDuration + redHoldDuration + redFadeOutDuration) StopRedOverlay();
    }

    void StopRedOverlay()
    {
        redStartedAt = -1f;
        if (redOverlay != null) redOverlay.color = new Color(overlayColor.r, overlayColor.g, overlayColor.b, 0f);
        if (redOverlayRoot != null) redOverlayRoot.SetActive(false);
    }

    void ResetLocalPresentation()
    {
        StopRedOverlay();
        deathStartedAt = -1f;
        losePresentationActive = false;
        deathAudioPlayed = false;
        foreach (var pair in ownDeathBodyVisibility)
            if (pair.Key != null) pair.Key.forceRenderingOff = pair.Value;
        ownDeathBodyVisibility.Clear();
        ownDeathBodyRevealed = false;
        if (riseOffsetApplied && riseRoot != null && (riseRoot.position - lastRisePosition).sqrMagnitude < 0.0001f)
            riseRoot.position = riseStartPosition;
        // If a new scene has already teleported the rig, preserve its new spawn position.
        riseRoot = null;
        riseOffsetApplied = false;
        if (deathFade != null) deathFade.alpha = 1f;
        if (resultFade != null) resultFade.alpha = 1f;
        if (resultVeil != null) resultVeil.color = new Color(0f, 0f, 0f, 0.85f);
    }
}
