using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Timeline;
using UnityEngine.UI;

namespace LiveStock.MV
{
    /// <summary>
    /// MV 攝影棚總控：切換佈景、舞蹈（Timeline）、伴舞羊與特效開關，並管理每個鏡頭的 RenderTexture。
    /// 每個鏡頭都是獨立的 Camera，各自輸出到 RenderTexture，由 MV 錄影視窗同時錄成多支影片。
    /// </summary>
    public sealed class MVStudio : MonoBehaviour
    {
        /// <summary>錄影工具在 Editor 用來告知「這次 Play 由錄影控制，不要自動播放」。</summary>
        public const string RecordingSessionKey = "LiveStock.MV.Recording.Active";

        [Serializable]
        public sealed class SetEntry
        {
            public string name;
            public GameObject root;
            [Tooltip("null 時鏡頭用純色背景。")] public Material skybox;
            public Color background = Color.black;
            public Color ambientSky = Color.gray, ambientEquator = Color.gray, ambientGround = Color.black;
            public bool fog;
            public Color fogColor = Color.gray;
            public float fogDensity = 0.01f;
        }

        [Serializable]
        public sealed class DanceEntry
        {
            public string name;
            public PlayableDirector director;
        }

        [Serializable]
        public sealed class ShotEntry
        {
            public string name;
            public Camera camera;
            public RawImage monitor;
        }

        [Header("內容")]
        public List<SetEntry> sets = new List<SetEntry>();
        public List<DanceEntry> dances = new List<DanceEntry>();
        public List<ShotEntry> shots = new List<ShotEntry>();
        public GameObject backupDancers;
        public GameObject effects;

        [Header("目前選擇（直接按 Play 時使用）")]
        public int setIndex;
        public int danceIndex;
        public bool showBackupDancers = true;
        public bool showEffects = true;
        [Tooltip("節拍表（速度會變的歌用這個）。有設定時燈光依節拍表閃爍，沒有才用下面的固定 BPM。")]
        public MVBeatMap beatMap;
        [Tooltip("固定 BPM，只在沒有節拍表時使用。")] public float bpm = 120f;
        public Vector2Int resolution = new Vector2Int(1920, 1080);

        public PlayableDirector CurrentDirector =>
            danceIndex >= 0 && danceIndex < dances.Count ? dances[danceIndex].director : null;

        /// <summary>目前舞蹈的播放時間（秒），沒有播放時回傳 Time.time。</summary>
        public double MusicTime => CurrentDirector != null && CurrentDirector.isActiveAndEnabled ? CurrentDirector.time : Time.time;

        private PlayableAsset cachedTimeline;
        private double cachedMusicStart, cachedMusicClipIn;

        /// <summary>
        /// 目前第幾拍（含小數）。有節拍表時，會先找出音樂片段在 Timeline 上的起點，
        /// 所以把音樂片段往後拖，燈光也會跟著對齊。
        /// </summary>
        public double CurrentBeat
        {
            get
            {
                double t = MusicTime;
                if (beatMap == null || !beatMap.IsValid) return t * Mathf.Max(1f, bpm) / 60.0;
                FindMusicClip();
                return beatMap.BeatAt(t - cachedMusicStart + cachedMusicClipIn);
            }
        }

        /// <summary>目前的 BPM（節拍表的瞬時速度，或固定 BPM）。</summary>
        public float CurrentBpm
        {
            get
            {
                if (beatMap == null || !beatMap.IsValid) return bpm;
                FindMusicClip();
                return beatMap.BpmAt(MusicTime - cachedMusicStart + cachedMusicClipIn);
            }
        }

        private void FindMusicClip()
        {
            var asset = CurrentDirector != null ? CurrentDirector.playableAsset : null;
#if !UNITY_EDITOR
            if (asset == cachedTimeline) return;
#endif
            cachedTimeline = asset;
            cachedMusicStart = cachedMusicClipIn = 0;
            if (!(asset is TimelineAsset timeline)) return;
            foreach (var track in timeline.GetOutputTracks())
            {
                if (!(track is AudioTrack) || track.muted) continue;
                foreach (var clip in track.GetClips())
                {
                    if (clip.asset is AudioPlayableAsset audio && (beatMap.music == null || audio.clip == beatMap.music))
                    {
                        cachedMusicStart = clip.start;
                        cachedMusicClipIn = clip.clipIn;
                        return;
                    }
                }
            }
        }

        private void Start()
        {
            Apply(setIndex, danceIndex, showBackupDancers, showEffects);
            SetResolution(resolution.x, resolution.y);
#if UNITY_EDITOR
            if (UnityEditor.SessionState.GetBool(RecordingSessionKey, false)) return; // 由錄影工具啟動播放
#endif
            Play();
        }

        /// <summary>切換佈景、舞蹈與開關。編輯模式也可呼叫（預覽）。</summary>
        public void Apply(int set, int dance, bool dancers, bool fx)
        {
            setIndex = Mathf.Clamp(set, 0, Mathf.Max(0, sets.Count - 1));
            danceIndex = Mathf.Clamp(dance, 0, Mathf.Max(0, dances.Count - 1));
            showBackupDancers = dancers;
            showEffects = fx;

            for (int i = 0; i < sets.Count; i++)
                if (sets[i].root != null) sets[i].root.SetActive(i == setIndex);
            for (int i = 0; i < dances.Count; i++)
                if (dances[i].director != null) dances[i].director.gameObject.SetActive(i == danceIndex);
            if (backupDancers != null) backupDancers.SetActive(dancers);
            if (effects != null) effects.SetActive(fx);

            if (sets.Count == 0) return;
            var s = sets[setIndex];
            RenderSettings.skybox = s.skybox;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = s.ambientSky;
            RenderSettings.ambientEquatorColor = s.ambientEquator;
            RenderSettings.ambientGroundColor = s.ambientGround;
            RenderSettings.fog = s.fog;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = s.fogColor;
            RenderSettings.fogDensity = s.fogDensity;
            foreach (var shot in shots)
            {
                if (shot.camera == null) continue;
                shot.camera.clearFlags = s.skybox != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                shot.camera.backgroundColor = s.background;
            }
        }

        /// <summary>從頭播放目前的舞蹈。</summary>
        public void Play()
        {
            var director = CurrentDirector;
            if (director == null) return;
            director.time = 0;
            director.Play();
        }

        /// <summary>為每個鏡頭建立指定解析度的 RenderTexture，並接到監看牆。</summary>
        public void SetResolution(int width, int height)
        {
            resolution = new Vector2Int(width, height);
            foreach (var shot in shots)
            {
                if (shot.camera == null) continue;
                var old = shot.camera.targetTexture;
                if (old != null && old.width == width && old.height == height && !IsAsset(old)) continue;
                var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { name = "RT_" + shot.name, antiAliasing = 1 };
                rt.Create();
                shot.camera.targetTexture = rt;
                if (shot.monitor != null) shot.monitor.texture = rt;
                if (old != null && !IsAsset(old)) { old.Release(); Destroy(old); }
            }
        }

        private static bool IsAsset(RenderTexture rt)
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.Contains(rt);
#else
            return false;
#endif
        }
    }
}
