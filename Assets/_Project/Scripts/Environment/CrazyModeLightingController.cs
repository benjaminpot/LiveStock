using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>Plays local environment and gate-light visuals from the replicated MainGame state.</summary>
public sealed class CrazyModeLightingController : MonoBehaviour
{
    [Serializable]
    sealed class WarningLamp
    {
        [SerializeField] Renderer emissionRenderer;
        [SerializeField, Min(0)] int materialSlot = 2;
        [SerializeField] Light pointLight;
        [SerializeField] bool enablePointLight = true;
        [SerializeField] float phaseOffset;

        [NonSerialized] internal MaterialPropertyBlock originalBlock;
        [NonSerialized] internal MaterialPropertyBlock effectBlock;
        [NonSerialized] internal Color originalEmission;
        [NonSerialized] internal float originalLightIntensity;
        [NonSerialized] internal bool validEmission;

        internal void Capture(int emissionId)
        {
            if (emissionRenderer != null && materialSlot >= 0 && materialSlot < emissionRenderer.sharedMaterials.Length)
            {
                var material = emissionRenderer.sharedMaterials[materialSlot];
                if (material != null && material.HasProperty(emissionId))
                {
                    originalEmission = material.GetColor(emissionId);
                    originalBlock = new MaterialPropertyBlock();
                    effectBlock = new MaterialPropertyBlock();
                    emissionRenderer.GetPropertyBlock(originalBlock, materialSlot);
                    emissionRenderer.GetPropertyBlock(effectBlock, materialSlot);
                    effectBlock.SetColor(emissionId, originalEmission);
                    validEmission = true;
                }
            }
            if (pointLight != null) originalLightIntensity = pointLight.intensity;
        }

        internal void SetEmission(float multiplier)
        {
            if (!validEmission || emissionRenderer == null) return;
            effectBlock.SetColor(EmissionColorId, originalEmission * multiplier);
            emissionRenderer.SetPropertyBlock(effectBlock, materialSlot);
        }

        internal void RestoreEmission()
        {
            if (validEmission && emissionRenderer != null)
                emissionRenderer.SetPropertyBlock(originalBlock, materialSlot);
        }

        internal void SetLight(float multiplier, bool active)
        {
            if (pointLight == null) return;
            if (!enablePointLight)
            {
                pointLight.intensity = originalLightIntensity;
                pointLight.enabled = false;
                return;
            }
            pointLight.intensity = active ? originalLightIntensity * multiplier : originalLightIntensity;
            pointLight.enabled = active;
        }

        internal float PhaseOffset => phaseOffset;
    }

    [Serializable]
    sealed class WhiteLampEmission
    {
        [SerializeField] Renderer emissionRenderer;
        [SerializeField, Min(0)] int materialSlot;

        [NonSerialized] MaterialPropertyBlock originalBlock;
        [NonSerialized] MaterialPropertyBlock effectBlock;
        [NonSerialized] Color originalEmission;
        [NonSerialized] bool validEmission;

        internal void Capture(int emissionId)
        {
            if (emissionRenderer == null || materialSlot < 0 || materialSlot >= emissionRenderer.sharedMaterials.Length) return;
            var material = emissionRenderer.sharedMaterials[materialSlot];
            if (material == null || !material.HasProperty(emissionId)) return;

            originalEmission = material.GetColor(emissionId);
            originalBlock = new MaterialPropertyBlock();
            effectBlock = new MaterialPropertyBlock();
            emissionRenderer.GetPropertyBlock(originalBlock, materialSlot);
            emissionRenderer.GetPropertyBlock(effectBlock, materialSlot);
            effectBlock.SetColor(emissionId, originalEmission);
            validEmission = true;
        }

        internal void SetActive(bool active, int emissionId)
        {
            if (!validEmission || emissionRenderer == null) return;
            effectBlock.SetColor(emissionId, active ? originalEmission : Color.black);
            emissionRenderer.SetPropertyBlock(effectBlock, materialSlot);
        }

        internal void Restore()
        {
            if (validEmission && emissionRenderer != null)
                emissionRenderer.SetPropertyBlock(originalBlock, materialSlot);
        }
    }

    static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

    [Header("Environment")]
    [SerializeField, Tooltip("Skybox used in normal mode.")] Material normalSkybox;
    [SerializeField, Tooltip("Skybox switched in during crazy mode.")] Material crazyModeSkybox;
    [SerializeField] Light directionalLight;
    [SerializeField, Min(0f), Tooltip("Total time to blend into crazy-mode environment.")] float transitionDuration = 3f;
    [SerializeField, Range(0f, 1f), Tooltip("Transition progress at which the skybox changes.")] float skyboxSwitchProgress = 0.5f;
    [SerializeField, Range(0.01f, 1f)] float crazyDirectionalIntensityMultiplier = 0.2f;
    [SerializeField, Tooltip("Cool blue-gray directional-light color.")] Color crazyDirectionalColor = new Color32(137, 159, 202, 255);
    [SerializeField, Range(0f, 1f)] float crazyAmbientIntensityMultiplier = 0.3f;
    [SerializeField, Tooltip("Used when the active ambient mode is Flat or Trilight; Skybox ambient derives its color from the selected skybox.")]
    Color crazyAmbientColor = new Color32(137, 159, 202, 255);

    [Header("Effect timing")]
    [SerializeField, Min(0f), Tooltip("CCTV and gate lamps activate at this time after the transition begins.")] float effectsActivationTime = 1.5f;
    [SerializeField] GameObject[] cctvCrazyModeEffects = Array.Empty<GameObject>();
    [SerializeField] Light[] gateWhiteLights = Array.Empty<Light>();
    [SerializeField] WhiteLampEmission[] gateWhiteEmissions = Array.Empty<WhiteLampEmission>();

    [Header("Gate warning lamps")]
    [SerializeField] WarningLamp[] warningLamps = Array.Empty<WarningLamp>();
    [SerializeField, Min(0.01f), Tooltip("Duration of one smooth bright-dim-bright cycle.")] float flashPeriod = 1.5f;
    [SerializeField, Min(0f)] float minimumEmissionMultiplier = 0.2f;
    [SerializeField, Min(0f)] float maximumEmissionMultiplier = 1f;
    [SerializeField, Range(0f, 1f)] float minimumPointLightMultiplier = 0.2f;
    [SerializeField, Range(0f, 1f)] float maximumPointLightMultiplier = 1f;

    RenderSettingsSnapshot originalSettings;
    float originalDirectionalIntensity;
    Color originalDirectionalColor;
    Coroutine transitionRoutine;
    Coroutine flashRoutine;
    bool hasReceivedState;
    bool appliedCrazyMode;
    bool effectsAreActive;

    void Awake()
    {
        // RenderSettings are captured on the first replicated state instead (see ApplyReplicatedState): during a
        // Single scene load Awake can run before this scene becomes active, so RenderSettings still hold the
        // previous scene's ambient values here.
        if (directionalLight != null)
        {
            originalDirectionalIntensity = directionalLight.intensity;
            originalDirectionalColor = directionalLight.color;
        }

        foreach (var lamp in warningLamps)
            if (lamp != null) lamp.Capture(EmissionColorId);
        foreach (var lamp in gateWhiteEmissions)
            if (lamp != null) lamp.Capture(EmissionColorId);

        ApplyNormalMode();
    }

    /// <summary>Called by NetworkWorld.Render on each local rendering endpoint.</summary>
    internal void ApplyReplicatedState(bool gatesOpening, LobbySessionState.SessionPhase phase)
    {
        bool crazy = gatesOpening && phase == LobbySessionState.SessionPhase.Running;
        if (!hasReceivedState)
        {
            hasReceivedState = true;
            originalSettings = new RenderSettingsSnapshot();
            appliedCrazyMode = crazy;
            if (crazy) ApplyCrazyModeImmediately();
            else ApplyNormalMode();
            return;
        }

        if (crazy == appliedCrazyMode) return;
        appliedCrazyMode = crazy;
        if (crazy) BeginTransition();
        else ApplyNormalMode();
    }

    void BeginTransition()
    {
        StopAnimations();
        effectsAreActive = false;
        if (transitionDuration <= 0f)
        {
            ApplyCrazyModeImmediately();
            return;
        }

        transitionRoutine = StartCoroutine(TransitionToCrazyMode());
    }

    IEnumerator TransitionToCrazyMode()
    {
        float elapsed = 0f;
        float switchTime = transitionDuration * skyboxSwitchProgress;
        bool skyboxChanged = false;
        while (elapsed < transitionDuration)
        {
            elapsed = Mathf.Min(elapsed + Time.unscaledDeltaTime, transitionDuration);
            float progress = elapsed / transitionDuration;
            ApplyEnvironment(progress);

            if (!skyboxChanged && elapsed >= switchTime)
            {
                SwitchToCrazySkybox();
                skyboxChanged = true;
            }
            if (!effectsAreActive && elapsed >= effectsActivationTime) ActivateCrazyEffects();
            yield return null;
        }

        ApplyEnvironment(1f);
        if (!skyboxChanged) SwitchToCrazySkybox();
        if (!effectsAreActive) ActivateCrazyEffects();
        transitionRoutine = null;
    }

    void ApplyEnvironment(float progress)
    {
        if (originalSettings == null) return;
        if (directionalLight != null)
        {
            directionalLight.intensity = Mathf.Lerp(originalDirectionalIntensity,
                originalDirectionalIntensity * crazyDirectionalIntensityMultiplier, progress);
            directionalLight.color = Color.Lerp(originalDirectionalColor, crazyDirectionalColor, progress);
        }
        RenderSettings.ambientIntensity = Mathf.Lerp(originalSettings.AmbientIntensity,
            originalSettings.AmbientIntensity * crazyAmbientIntensityMultiplier, progress);

        Color ambientTarget = crazyAmbientColor * crazyAmbientIntensityMultiplier;
        if (originalSettings.AmbientMode == AmbientMode.Flat)
        {
            RenderSettings.ambientLight = Color.Lerp(originalSettings.AmbientLight, ambientTarget, progress);
        }
        else if (originalSettings.AmbientMode == AmbientMode.Trilight)
        {
            RenderSettings.ambientSkyColor = Color.Lerp(originalSettings.AmbientSkyColor, ambientTarget, progress);
            RenderSettings.ambientEquatorColor = Color.Lerp(originalSettings.AmbientEquatorColor,
                ambientTarget * 0.65f, progress);
            RenderSettings.ambientGroundColor = Color.Lerp(originalSettings.AmbientGroundColor,
                ambientTarget * 0.3f, progress);
        }
    }

    void SwitchToCrazySkybox()
    {
        if (crazyModeSkybox != null) RenderSettings.skybox = crazyModeSkybox;
        DynamicGI.UpdateEnvironment();
    }

    void ActivateCrazyEffects()
    {
        foreach (var effect in cctvCrazyModeEffects)
            if (effect != null) effect.SetActive(true);
        foreach (var light in gateWhiteLights)
            if (light != null) light.enabled = true;
        foreach (var lamp in gateWhiteEmissions)
            if (lamp != null) lamp.SetActive(true, EmissionColorId);
        effectsAreActive = true;

        if (flashRoutine != null) StopCoroutine(flashRoutine);
        flashRoutine = StartCoroutine(FlashWarningLamps());
    }

    IEnumerator FlashWarningLamps()
    {
        while (appliedCrazyMode)
        {
            float period = Mathf.Max(0.01f, flashPeriod);
            float time = Time.unscaledTime;
            foreach (var lamp in warningLamps)
            {
                if (lamp == null) continue;
                float wave = 0.5f + 0.5f * Mathf.Sin(((time + lamp.PhaseOffset) / period) * Mathf.PI * 2f);
                lamp.SetEmission(Mathf.Lerp(minimumEmissionMultiplier, maximumEmissionMultiplier, wave));
                lamp.SetLight(Mathf.Lerp(minimumPointLightMultiplier, maximumPointLightMultiplier, wave), true);
            }
            yield return null;
        }
        flashRoutine = null;
    }

    void ApplyCrazyModeImmediately()
    {
        StopAnimations();
        ApplyEnvironment(1f);
        SwitchToCrazySkybox();
        ActivateCrazyEffects();
    }

    void ApplyNormalMode()
    {
        StopAnimations();
        originalSettings?.Restore();
        if (directionalLight != null)
        {
            directionalLight.intensity = originalDirectionalIntensity;
            directionalLight.color = originalDirectionalColor;
        }
        if (normalSkybox != null) RenderSettings.skybox = normalSkybox;

        foreach (var effect in cctvCrazyModeEffects)
            if (effect != null) effect.SetActive(false);
        foreach (var light in gateWhiteLights)
            if (light != null) light.enabled = false;
        foreach (var lamp in gateWhiteEmissions)
            if (lamp != null) lamp.SetActive(false, EmissionColorId);
        foreach (var lamp in warningLamps)
        {
            if (lamp == null) continue;
            lamp.SetEmission(0f);
            lamp.SetLight(0f, false);
        }
        effectsAreActive = false;
    }

    void StopAnimations()
    {
        if (transitionRoutine != null) StopCoroutine(transitionRoutine);
        if (flashRoutine != null) StopCoroutine(flashRoutine);
        transitionRoutine = null;
        flashRoutine = null;
    }

    void OnDestroy()
    {
        // Not ApplyNormalMode: during a scene change RenderSettings already belong to the next scene,
        // so restoring this scene's ambient/skybox here would overwrite the Lobby's lighting.
        StopAnimations();
        foreach (var lamp in warningLamps)
            if (lamp != null) lamp.RestoreEmission();
        foreach (var lamp in gateWhiteEmissions)
            if (lamp != null) lamp.Restore();
    }

    sealed class RenderSettingsSnapshot
    {
        internal readonly bool Captured = true;
        readonly AmbientMode ambientMode = RenderSettings.ambientMode;
        readonly Color ambientLight = RenderSettings.ambientLight;
        readonly Color ambientSkyColor = RenderSettings.ambientSkyColor;
        readonly Color ambientEquatorColor = RenderSettings.ambientEquatorColor;
        readonly Color ambientGroundColor = RenderSettings.ambientGroundColor;
        readonly float ambientIntensity = RenderSettings.ambientIntensity;

        internal float AmbientIntensity => ambientIntensity;
        internal AmbientMode AmbientMode => ambientMode;
        internal Color AmbientLight => ambientLight;
        internal Color AmbientSkyColor => ambientSkyColor;
        internal Color AmbientEquatorColor => ambientEquatorColor;
        internal Color AmbientGroundColor => ambientGroundColor;

        internal void Restore()
        {
            RenderSettings.ambientMode = ambientMode;
            RenderSettings.ambientLight = ambientLight;
            RenderSettings.ambientSkyColor = ambientSkyColor;
            RenderSettings.ambientEquatorColor = ambientEquatorColor;
            RenderSettings.ambientGroundColor = ambientGroundColor;
            RenderSettings.ambientIntensity = ambientIntensity;
        }
    }
}
