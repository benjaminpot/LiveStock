using Fusion;
using LiveStock.Multiplayer;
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
    [Header("Local death / victory camera (metres / seconds)")]
    [SerializeField, Min(0f)] float retreatDistance = 2.5f;
    [SerializeField, Min(0f), InspectorName("Movement Start Delay")] float riseStartDelay = 0.1f;
    [SerializeField, Min(0f)] float riseHeight = 0.6f;
    [SerializeField, Min(0f), InspectorName("Movement Duration")] float riseDuration = 1f;
    [SerializeField, InspectorName("Movement Curve")] AnimationCurve riseAnimationCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
    [SerializeField, Tooltip("Solid scene obstacles; sheep and triggers are excluded from queries.")]
    LayerMask obstacleLayerMask = ~0;
    [SerializeField, Min(0f)] float obstacleSafetyDistance = 0.1f;
    [SerializeField, Min(0.01f)] float obstacleProbeRadius = 0.15f;
    [Header("Death and lose UI timing")]
    [SerializeField, Range(0f, 1f), Tooltip("Black background opacity behind YOU WIN; keeps the scene visible.")]
    float winBackgroundAlpha = 0.35f;
    [SerializeField, Min(0f)] float deathUIShowDelay = 1.5f;
    [SerializeField, Min(0f)] float deathUIFadeDuration = 0.3f;
    [SerializeField, Min(0f), InspectorName("Game Over UI Show Delay")] float loseUIShowDelay = 0.5f;
    [SerializeField, Min(0f), InspectorName("Game Over UI Fade Duration")] float loseUIFadeDuration = 0.3f;
    [SerializeField, Min(0f), Tooltip("Safety timeout if a kill-ended round arrives before this client's death RPC and avatar state. Non-kill results do not wait.")]
    float localDeathEventGraceDuration = 2f;

    CanvasGroup deathFade, resultFade;
    Image redOverlay, resultVeil;
    GameObject redOverlayRoot;
    float redStartedAt = -1f, deathStartedAt = -1f, cameraStartedAt = -1f, loseStartedAt;
    bool losePresentationActive, deathAudioPlayed, resultWon, presentationFailed, awaitingLocalDeath;
    Transform riseRoot;
    Vector3 riseStartPosition, lastRisePosition, deathCameraOffset;
    readonly RaycastHit[] obstacleHits = new RaycastHit[128];
    readonly Collider[] obstacleOverlaps = new Collider[128];
    bool deathCameraReleased;
    bool riseOffsetApplied, ownDeathBodyRevealed;
    readonly System.Collections.Generic.Dictionary<Renderer, bool> ownDeathBodyVisibility = new();

    void PlayDeathAudioOnce()
    {
        if (deathAudioPlayed) return;
        deathAudioPlayed = true;
        PlayDeathAudio();
    }

    // Shared by ordinary deaths and the final victim, irrespective of result/death event order.
    void BeginIndividualDeathPresentation()
    {
        deathStartedAt = Time.unscaledTime;
        awaitingLocalDeath = false;
        if (deathFade != null) deathFade.alpha = 0f;
        if (resultFade != null) resultFade.alpha = 0f;
        if (resultPanel != null) resultPanel.SetActive(false);
        if (state == SpectatorState.Result) losePresentationActive = true;
        try
        {
            PlayDeathAudioOnce();
            StartRedOverlay();
            BeginLocalCameraRetreat();
        }
        catch (System.Exception exception) { FailLocalPresentation(exception); }
    }

    void BeginLocalCameraRetreat()
    {
        cameraStartedAt = Time.unscaledTime;
        deathCameraReleased = false;
        riseRoot = poseSource != null ? poseSource.RigRoot : null;
        if (riseRoot == null && owner.LocalVRRig != null) riseRoot = owner.LocalVRRig.transform;
        var eye = overlay != null ? overlay.transform.parent : null;
        Vector3 forward = eye != null ? Vector3.ProjectOnPlane(eye.forward, Vector3.up) : Vector3.zero;
        if (forward.sqrMagnitude < 0.0001f && riseRoot != null)
            forward = Vector3.ProjectOnPlane(riseRoot.forward, Vector3.up);
        if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
        deathCameraOffset = -forward.normalized * Mathf.Max(0f, retreatDistance)
            + Vector3.up * Mathf.Max(0f, riseHeight);
        if (riseRoot != null)
        {
            riseStartPosition = lastRisePosition = riseRoot.position;
            if (eye != null) deathCameraOffset = ClampDeathCameraPath(eye.position, deathCameraOffset);
        }
    }

    void BeginWinPresentation()
    {
        StopRedOverlay();
        losePresentationActive = false;
        awaitingLocalDeath = false;
        if (resultFade != null) resultFade.alpha = 1f;
        if (resultVeil != null) resultVeil.color = new Color(0f, 0f, 0f, winBackgroundAlpha);
        // A previously eliminated viewer keeps their existing death/spectator view, without a second retreat.
        if (deathStartedAt >= 0f || presentationFailed) return;
        try { BeginLocalCameraRetreat(); }
        catch (System.Exception exception) { FailLocalPresentation(exception); }
    }

    bool LocalCameraRetreatActive => cameraStartedAt >= 0f && !deathCameraReleased && riseRoot != null;

    void BeginLosePresentation(bool wasPlaying)
    {
        loseStartedAt = Time.unscaledTime;
        losePresentationActive = true;
        var round = LobbySessionState.For(owner.Runner);
        awaitingLocalDeath = wasPlaying && deathStartedAt < 0f && round != null && round.HuntersWinByElimination;
        if (resultFade != null) resultFade.alpha = 0f;
        // Preserve the world as the background; the original result layout is unchanged.
        if (resultVeil != null) resultVeil.color = Color.clear;
    }

    float DeathUIReadyDelay => Mathf.Max(deathUIShowDelay, riseStartDelay + riseDuration);

    bool IsCameraObstacle(Collider collider)
    {
        if (collider == null || collider.isTrigger) return false;
        if (riseRoot != null && collider.transform.IsChildOf(riseRoot)) return false;
        // Animals (including the dying local body) must not shorten their own camera presentation.
        return collider.GetComponentInParent<VRNetworkAvatar>() == null
            && collider.GetComponentInParent<NetworkNpcAuthorityGate>() == null;
    }

    Vector3 ClampDeathCameraPath(Vector3 origin, Vector3 offset)
    {
        if (offset.sqrMagnitude < 0.000001f || owner.Runner == null) return Vector3.zero;
        var physics = owner.Runner.GetPhysicsScene();
        if (!physics.IsValid()) return Vector3.zero;
        float radius = Mathf.Max(0.01f, obstacleProbeRadius);
        int overlaps = physics.OverlapSphere(origin, radius, obstacleOverlaps,
            obstacleLayerMask, QueryTriggerInteraction.Ignore);
        if (overlaps == obstacleOverlaps.Length) return Vector3.zero;
        for (int i = 0; i < overlaps; i++)
            if (IsCameraObstacle(obstacleOverlaps[i])) return Vector3.zero;
        float distance = offset.magnitude;
        int count = physics.SphereCast(origin, radius, offset / distance, obstacleHits,
            distance + obstacleSafetyDistance, obstacleLayerMask, QueryTriggerInteraction.Ignore);
        // Conservatively stop if a saturated query might have omitted a closer wall.
        if (count == obstacleHits.Length) return Vector3.zero;
        float allowed = distance;
        for (int i = 0; i < count; i++)
            if (IsCameraObstacle(obstacleHits[i].collider))
                allowed = Mathf.Min(allowed, Mathf.Max(0f, obstacleHits[i].distance - obstacleSafetyDistance));
        return offset * (allowed / distance);
    }

    void TickLocalCameraRetreat()
    {
        if (state == SpectatorState.Spectating) return;
        if (deathStartedAt >= 0f || resultWon) RevealExistingSheepBody();
        if (cameraStartedAt < 0f) return;
        if (deathCameraReleased) return;
        float elapsed = Time.unscaledTime - cameraStartedAt;
        if (riseRoot == null || elapsed < riseStartDelay) return;
        float progress = Fade(elapsed - riseStartDelay, riseDuration);
        float eased = riseAnimationCurve != null && riseAnimationCurve.length > 0
            ? Mathf.Clamp01(riseAnimationCurve.Evaluate(progress)) : Mathf.SmoothStep(0f, 1f, progress);
        Vector3 desired = riseStartPosition + deathCameraOffset * eased;
        Vector3 step = desired - riseRoot.position;
        var eye = overlay != null ? overlay.transform.parent : null;
        if (eye != null && step.sqrMagnitude > 0.000001f)
        {
            Vector3 allowed = ClampDeathCameraPath(eye.position, step);
            if ((allowed - step).sqrMagnitude > 0.000001f)
            {
                // A new obstacle entered the path: finish at this safe endpoint, without a later catch-up jump.
                deathCameraOffset = riseRoot.position + allowed - riseStartPosition;
                deathCameraReleased = true;
            }
            step = allowed;
        }
        riseRoot.position += step;
        lastRisePosition = riseRoot.position;
        riseOffsetApplied = true;
        if (progress >= 1f) deathCameraReleased = true;
    }

    void ReleaseDeathCameraToSpectator()
    {
        // The resulting root position becomes the spectator's actual starting position (no extra offset node).
        // Stop owning it before locomotion/teleports resume so later ticks or cleanup cannot snap it back.
        deathCameraReleased = true;
        riseOffsetApplied = false;
        riseRoot = null;
        StopRedOverlay();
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
        if (presentationFailed)
        {
            if (state == SpectatorState.Result && resultPanel != null)
            {
                resultPanel.SetActive(true);
                if (resultFade != null) resultFade.alpha = 1f;
                losePresentationActive = false;
            }
            return;
        }
        try
        {
            TickRedOverlay();
            TickLocalCameraRetreat();
            if (state == SpectatorState.DeathPrompt && deathStartedAt >= 0f)
            {
                float elapsed = Time.unscaledTime - deathStartedAt;
                if (elapsed >= DeathUIReadyDelay)
                {
                    if (deathPanel != null) deathPanel.SetActive(true);
                    if (deathFade != null) deathFade.alpha = Fade(elapsed - DeathUIReadyDelay, deathUIFadeDuration);
                }
            }
            if (!losePresentationActive) return;
            // A still-playing client in a kill-ended round is awaiting its own elimination. Give that
            // authoritative RPC/snapshot time to arrive before exposing the result, with a bounded fallback.
            if (awaitingLocalDeath)
            {
                if (Time.unscaledTime < loseStartedAt + Mathf.Max(loseUIShowDelay, localDeathEventGraceDuration)) return;
                awaitingLocalDeath = false;
            }
            float showAt = loseStartedAt + loseUIShowDelay;
            // Only a confirmed local death extends the result deadline. Other peers never replay its effects.
            if (deathStartedAt >= 0f) showAt = Mathf.Max(showAt, deathStartedAt + DeathUIReadyDelay);
            float fadeTime = Time.unscaledTime - showAt;
            if (fadeTime >= 0f)
            {
                if (resultPanel != null) resultPanel.SetActive(true);
                if (resultFade != null) resultFade.alpha = Fade(fadeTime, loseUIFadeDuration);
            }
            if (fadeTime >= loseUIFadeDuration) losePresentationActive = false;
        }
        catch (System.Exception exception) { FailLocalPresentation(exception); }
    }

    void FailLocalPresentation(System.Exception exception)
    {
        Debug.LogException(exception, this);
        ResetLocalPresentation();
        presentationFailed = true;
        if (state == SpectatorState.Result && resultPanel != null) resultPanel.SetActive(true);
        else if (state == SpectatorState.DeathPrompt && deathPanel != null) deathPanel.SetActive(true);
    }

    void RevealExistingSheepBody()
    {
        if (ownDeathBodyRevealed) return;
        var avatar = VRNetworkAvatar.LocalFor(owner.Runner);
        if (avatar == null || (!avatar.IsDying && !resultWon)) return;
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
        cameraStartedAt = -1f;
        losePresentationActive = false;
        awaitingLocalDeath = false;
        deathAudioPlayed = false;
        presentationFailed = false;
        deathCameraReleased = false;
        deathCameraOffset = Vector3.zero;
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
