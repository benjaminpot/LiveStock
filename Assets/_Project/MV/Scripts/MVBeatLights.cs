using UnityEngine;

namespace LiveStock.MV
{
    /// <summary>
    /// 迪斯可佈景：地板燈格隨拍子換色閃爍、聚光燈掃動、鏡面球旋轉。
    /// 以舞蹈 Timeline 的時間計算（不是 Time.time），所以每次錄影的燈光都一樣，方便多機位剪輯對齊。
    /// </summary>
    public sealed class MVBeatLights : MonoBehaviour
    {
        private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        public MVStudio studio;
        public Renderer[] floorTiles;
        public Transform[] sweepLights;
        public Transform mirrorBall;
        public Color[] palette =
        {
            new Color(1f, 0.2f, 0.6f), new Color(0.2f, 0.8f, 1f), new Color(1f, 0.85f, 0.2f), new Color(0.5f, 1f, 0.3f), new Color(0.7f, 0.3f, 1f)
        };
        [Min(0f)] public float tileIntensity = 3f;
        [Tooltip("聚光燈每拍轉幾度。")] public float degreesPerBeat = 30f;

        private MaterialPropertyBlock block;
        private Quaternion[] baseRotations;

        private void Awake()
        {
            block = new MaterialPropertyBlock();
            baseRotations = new Quaternion[sweepLights.Length];
            for (int i = 0; i < sweepLights.Length; i++) baseRotations[i] = sweepLights[i].localRotation;
        }

        private void LateUpdate()
        {
            float t = studio != null ? (float)studio.MusicTime : Time.time;
            float bpm = studio != null ? Mathf.Max(1f, studio.bpm) : 120f;
            float beat = t * bpm / 60f;
            int whole = Mathf.FloorToInt(beat);
            float pulse = Mathf.Lerp(0.25f, 1f, Mathf.Exp(-(beat - whole) * 4f));

            for (int i = 0; i < floorTiles.Length; i++)
            {
                var color = palette[(i * 7 + whole) % palette.Length];
                bool lit = ((i + whole) % 3) != 0;
                block.SetColor(BaseColor, color * 0.2f);
                block.SetColor(EmissionColor, lit ? color * (tileIntensity * pulse) : Color.black);
                floorTiles[i].SetPropertyBlock(block);
            }

            for (int i = 0; i < sweepLights.Length; i++)
            {
                float dir = i % 2 == 0 ? 1f : -1f;
                float yaw = Mathf.Sin(beat * Mathf.PI * 0.25f + i) * 35f * dir;
                float pitch = Mathf.Sin(beat * Mathf.PI * 0.5f + i * 1.3f) * 12f;
                sweepLights[i].localRotation = baseRotations[i] * Quaternion.Euler(pitch, yaw, 0f);
            }

            if (mirrorBall != null) mirrorBall.localRotation = Quaternion.Euler(0f, beat * degreesPerBeat * 0.5f, 0f);
        }
    }
}
