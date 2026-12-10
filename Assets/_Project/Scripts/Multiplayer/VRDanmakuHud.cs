using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Local VR player's danmaku: web chat and system broadcasts scroll right-to-left on a world-space board
/// fixed in front of and above the sheep body (it follows the body, not the head).
/// At most <see cref="MaxOnScreen"/> messages are on screen; the rest wait in a short queue where system
/// broadcasts go first and the oldest chat line is dropped once the queue is full.
/// Messages arrive from the server through NetworkWorld's danmaku RPC.
/// </summary>
public sealed class VRDanmakuHud : MonoBehaviour
{
    public const int MaxOnScreen = 6;
    const int MaxQueued = 20;
    // Canvas units at 0.0015 m per unit per metre of distance (the canvas is BodyDistance in front of the sheep).
    const float BodyDistance = 2f;
    const float MinEyeHeight = .3f;
    const float AreaWidth = 1150f;
    const float Speed = 240f;
    const float LaneGap = 90f;
    const float FontSize = 38f;
    const float Padding = 16f;
    static readonly float[] LaneY = { 440f, 375f, 310f, 245f };
    static readonly Color ChatColor = Color.white;
    static readonly Color SystemColor = new Color(1f, .86f, .2f);

    struct Pending
    {
        public string text;
        public bool system;
    }

    sealed class Item
    {
        public RectTransform rect;
        public Image backing;
        public TextMeshProUGUI label;
        public float width;
        public int lane;
    }

    readonly LinkedList<Pending> queue = new();
    readonly List<Item> active = new();
    readonly Stack<Item> pool = new();
    ConnectionManager owner;
    VRClientPoseSource poseSource;
    Canvas canvas;
    RectTransform area;

    /// <summary>Queues a message on the local VR player's HUD. Desktop clients ignore it.</summary>
    public static void Post(ConnectionManager owner, string author, string text, bool system)
    {
        if (owner == null || owner.IsDesktop || string.IsNullOrWhiteSpace(text)) return;
        var hud = owner.GetComponent<VRDanmakuHud>();
        if (hud == null) hud = owner.gameObject.AddComponent<VRDanmakuHud>();
        hud.Enqueue(system ? $"【系統】{text}" : string.IsNullOrWhiteSpace(author) ? text : $"{author}：{text}", system);
    }

    void Awake()
    {
        owner = GetComponent<ConnectionManager>();
        poseSource = GetComponent<VRClientPoseSource>();
    }

    void Enqueue(string text, bool system)
    {
        var entry = new Pending { text = text, system = system };
        if (system)
        {
            // System broadcasts jump ahead of chat but keep their own order.
            var node = queue.First;
            while (node != null && node.Value.system) node = node.Next;
            if (node != null) queue.AddBefore(node, entry);
            else queue.AddLast(entry);
        }
        else queue.AddLast(entry);

        while (queue.Count > MaxQueued)
        {
            var oldestChat = queue.First;
            while (oldestChat != null && oldestChat.Value.system) oldestChat = oldestChat.Next;
            queue.Remove(oldestChat ?? queue.First);
        }
    }

    void Update()
    {
        if (active.Count == 0 && queue.Count == 0) return;
        if (!EnsureCanvas()) return;

        float dx = Speed * Time.unscaledDeltaTime;
        for (int i = active.Count - 1; i >= 0; i--)
        {
            var item = active[i];
            var position = item.rect.anchoredPosition;
            position.x -= dx;
            item.rect.anchoredPosition = position;
            if (position.x + item.width >= -AreaWidth * .5f) continue;
            item.rect.gameObject.SetActive(false);
            pool.Push(item);
            active.RemoveAt(i);
        }

        while (active.Count < MaxOnScreen && queue.Count > 0)
        {
            int lane = FreeLane();
            if (lane < 0) break;
            var next = queue.First.Value;
            queue.RemoveFirst();
            Spawn(next, lane);
        }
    }

    /// <summary>Top-most lane whose last message has fully entered the view plus a gap, or -1.</summary>
    int FreeLane()
    {
        for (int lane = 0; lane < LaneY.Length; lane++)
        {
            bool free = true;
            foreach (var item in active)
            {
                if (item.lane != lane) continue;
                if (item.rect.anchoredPosition.x + item.width + LaneGap > AreaWidth * .5f) { free = false; break; }
            }
            if (free) return lane;
        }
        return -1;
    }

    void Spawn(Pending entry, int lane)
    {
        var item = pool.Count > 0 ? pool.Pop() : CreateItem();
        item.lane = lane;
        item.label.text = entry.text;
        item.label.color = entry.system ? SystemColor : ChatColor;
        item.backing.color = entry.system ? new Color(.25f, .15f, 0f, .55f) : new Color(0f, 0f, 0f, .45f);
        float textWidth = item.label.GetPreferredValues(entry.text, 4000f, FontSize * 1.4f).x;
        item.width = textWidth + Padding * 2f;
        item.rect.sizeDelta = new Vector2(item.width, FontSize * 1.45f);
        item.rect.anchoredPosition = new Vector2(AreaWidth * .5f, LaneY[lane]);
        item.rect.gameObject.SetActive(true);
        active.Add(item);
    }

    Item CreateItem()
    {
        var go = new GameObject("Danmaku", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(area, false);
        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.pivot = new Vector2(0f, .5f);
        var backing = go.GetComponent<Image>();
        backing.raycastTarget = false;

        var labelGo = new GameObject("Text", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        labelGo.transform.SetParent(go.transform, false);
        var labelRect = labelGo.GetComponent<RectTransform>();
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(Padding, 0f);
        labelRect.offsetMax = new Vector2(-Padding, 0f);
        var label = labelGo.GetComponent<TextMeshProUGUI>();
        label.font = VRGameplayFont.Asset;
        label.fontSize = FontSize;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Overflow;
        label.richText = false;
        label.raycastTarget = false;
        return new Item { rect = rect, backing = backing, label = label };
    }

    bool EnsureCanvas()
    {
        if (canvas != null) return true;
        if (owner == null) return false;
        Transform eye = owner.IsVRPreview && owner.PreviewCamera != null
            ? owner.PreviewCamera.transform
            : poseSource != null && poseSource.TrackingRig != null ? poseSource.TrackingRig.centerEyeAnchor : null;
        if (eye == null) return false;

        var root = new GameObject("VR Danmaku HUD", typeof(RectTransform), typeof(Canvas));
        // World space on the sheep body: it moves and turns with the body (locomotion, turning, spectator
        // teleports) but not with the head. The desktop VR preview has no body rig, so it stays on its camera.
        Transform body = !owner.IsVRPreview && owner.LocalVRRig != null ? owner.LocalVRRig.transform : null;
        if (body != null)
        {
            Vector3 forward = Vector3.ProjectOnPlane(body.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            forward.Normalize();
            Vector3 position = body.position + forward * BodyDistance
                + Vector3.up * Mathf.Max(eye.position.y - body.position.y, MinEyeHeight);
            root.transform.SetParent(body, false);
            root.transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward, Vector3.up));
            float bodyScale = Mathf.Max(body.lossyScale.x, 1e-4f);
            // Same angular size as the old 1 m head-locked HUD.
            root.transform.localScale = Vector3.one * (.0015f * BodyDistance / bodyScale);
        }
        else
        {
            root.transform.SetParent(eye, false);
            root.transform.localPosition = new Vector3(0f, 0f, 1f);
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one * .0015f;
        }
        canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 450;
        root.GetComponent<RectTransform>().sizeDelta = new Vector2(1500f, 1200f);

        var areaGo = new GameObject("Danmaku Area", typeof(RectTransform), typeof(RectMask2D));
        areaGo.transform.SetParent(root.transform, false);
        area = areaGo.GetComponent<RectTransform>();
        area.sizeDelta = new Vector2(AreaWidth, 1200f);
        return true;
    }

    void OnDestroy()
    {
        if (canvas != null) Destroy(canvas.gameObject);
    }
}
