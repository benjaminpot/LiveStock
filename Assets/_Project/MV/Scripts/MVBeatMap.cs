using System;
using UnityEngine;

namespace LiveStock.MV
{
    /// <summary>
    /// 一首歌的節拍時間表（秒，從音樂檔開頭算起）。適合速度會變的歌，例如越來越快的康康舞曲。
    /// 節拍由 Tools/MV/detect_beats.py 自動偵測產生，也可以在 Inspector 手動修正個別拍點。
    /// </summary>
    [CreateAssetMenu(menuName = "LiveStock/MV/Beat Map", fileName = "BeatMap")]
    public sealed class MVBeatMap : ScriptableObject
    {
        [Tooltip("這份節拍表對應的音樂。MVStudio 會在 Timeline 上找這個音樂片段的起點來對齊。")]
        public AudioClip music;

        [Tooltip("每一拍的時間（秒，從音樂檔開頭算起），必須由小到大排列。")]
        public float[] beats = Array.Empty<float>();

        [Tooltip("整體微調（秒）。燈光比音樂早就填正數，比音樂晚就填負數。")]
        public float offset;

        public bool IsValid => beats != null && beats.Length >= 2;

        /// <summary>
        /// 把音樂時間換成「第幾拍」（含小數）。整數部分是拍號，小數部分是在這一拍裡的進度。
        /// 第一拍之前和最後一拍之後，用最近的拍距往外推。
        /// </summary>
        public double BeatAt(double musicSeconds)
        {
            if (!IsValid) return 0;
            double t = musicSeconds - offset;
            int n = beats.Length;

            if (t <= beats[0]) return (t - beats[0]) / Math.Max(1e-3, beats[1] - beats[0]);
            if (t >= beats[n - 1]) return n - 1 + (t - beats[n - 1]) / Math.Max(1e-3, beats[n - 1] - beats[n - 2]);

            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (beats[mid] <= t) lo = mid; else hi = mid;
            }
            return lo + (t - beats[lo]) / Math.Max(1e-3, beats[hi] - beats[lo]);
        }

        /// <summary>某個時間點的瞬時 BPM（用前後拍距計算），給 Inspector 或除錯顯示用。</summary>
        public float BpmAt(double musicSeconds)
        {
            if (!IsValid) return 0f;
            int i = Mathf.Clamp((int)Math.Floor(BeatAt(musicSeconds)), 0, beats.Length - 2);
            return 60f / Mathf.Max(1e-3f, beats[i + 1] - beats[i]);
        }
    }
}
