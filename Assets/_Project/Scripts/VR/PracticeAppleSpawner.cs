using System.Collections.Generic;
using UnityEngine;

namespace LiveStock.VR
{
    /// <summary>
    /// Offline practice apples for the menu scene (Menu_VRClient): no network, no score. They are eaten the
    /// same way as in the game (stand close and lower the head), with the same progress bar and sounds.
    /// Each eaten apple respawns at once somewhere else in the area, randomly real or fake; a fake one
    /// leaves poop behind for a few seconds.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PracticeAppleSpawner : MonoBehaviour
    {
        [Header("Apple")]
        [SerializeField, Tooltip("NetworkApple prefab. Only its 'apple', 'PoopVisual' and 'EatProgress/Bar' children are copied.")]
        GameObject applePrefab;
        [SerializeField, Min(1)] int count = 3;
        [SerializeField, Range(0f, 1f), Tooltip("Chance that a spawned apple is fake and turns into poop.")]
        float fakeChance = 0.5f;

        [Header("Area (around this object)")]
        [SerializeField] Vector2 areaHalfExtents = new(1.2f, 1f);
        [SerializeField, Min(0f)] float minSpacing = 0.6f;
        [SerializeField, Min(0f), Tooltip("New apples do not appear closer than this to the player's head (horizontal).")]
        float minDistanceFromPlayer = 0.8f;

        [Header("Eating (same rules as FruitPickup)")]
        [SerializeField, Min(0.1f)] float eatSeconds = 3f;
        [SerializeField, Min(0.1f)] float drainSeconds = 3f;
        [SerializeField, Range(0f, 89f)] float headDownAngle = 30f;
        [SerializeField, Min(0.1f), Tooltip("Maximum horizontal distance from the head to the apple.")]
        float eatDistance = 0.9f;
        [SerializeField, Min(0f)] float poopSeconds = 3f;

        [Header("Sounds")]
        [SerializeField] AudioClip biteSound;
        [SerializeField] AudioClip successSound;
        [SerializeField] AudioClip failureSound;

        sealed class Apple
        {
            public Transform root;
            public AudioSource audio;
            public Transform bar, fill;
            public float fillWidth, groundOffset, progress, nextBite;
            public bool fake;
        }

        readonly List<Apple> apples = new();

        void Start()
        {
            if (applePrefab == null) { Debug.LogWarning("PracticeAppleSpawner: no apple prefab.", this); return; }
            for (int i = 0; i < count; i++)
            {
                var apple = Build(i);
                if (apple == null) return;
                apples.Add(apple);
                Respawn(apple, null);
            }
        }

        Apple Build(int index)
        {
            var source = applePrefab.transform;
            var model = source.Find("apple");
            if (model == null) { Debug.LogWarning("PracticeAppleSpawner: prefab has no 'apple' child.", this); return null; }

            var root = new GameObject($"Practice Apple {index + 1}").transform;
            root.SetParent(transform, false);
            var visual = Instantiate(model.gameObject, root, false);
            // Purely visual: nothing here should block the player or catch the UI rays.
            foreach (var collider in visual.GetComponentsInChildren<Collider>(true)) collider.enabled = false;

            var apple = new Apple { root = root };
            var bounds = new Bounds(root.position, Vector3.zero);
            bool any = false;
            foreach (var renderer in visual.GetComponentsInChildren<Renderer>(true))
            {
                if (!any) { bounds = renderer.bounds; any = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            apple.groundOffset = any ? root.position.y - bounds.min.y : 0.15f;

            var barSource = source.Find("EatProgress/Bar");
            if (barSource != null)
            {
                apple.bar = Instantiate(barSource.gameObject, root, false).transform;
                apple.bar.gameObject.SetActive(false);
                apple.fill = apple.bar.Find("Fill");
                if (apple.fill != null) apple.fillWidth = apple.fill.localScale.x;
            }

            apple.audio = root.gameObject.AddComponent<AudioSource>();
            apple.audio.playOnAwake = false;
            apple.audio.spatialBlend = 1f;
            apple.audio.rolloffMode = AudioRolloffMode.Linear;
            apple.audio.minDistance = 1f;
            apple.audio.maxDistance = 12f;
            return apple;
        }

        void Update()
        {
            if (apples.Count == 0) return;
            var head = HeadCamera();
            Apple eating = head != null ? EatenApple(head.transform) : null;
            float deltaTime = Time.deltaTime;

            foreach (var apple in apples)
            {
                bool beingEaten = apple == eating;
                apple.progress = Mathf.Clamp01(apple.progress + (beingEaten ? deltaTime / eatSeconds : -deltaTime / drainSeconds));
                if (beingEaten && biteSound != null && Time.time >= apple.nextBite)
                {
                    apple.audio.PlayOneShot(biteSound);
                    apple.nextBite = Time.time + biteSound.length;
                }
                if (beingEaten && apple.progress >= 1f)
                {
                    Finish(apple, head != null ? head.transform : null);
                    continue;
                }
                UpdateBar(apple, head);
            }
        }

        /// <summary>The closest apple within reach while the head is lowered, or null.</summary>
        Apple EatenApple(Transform head)
        {
            if (!IsHeadDown(head.forward)) return null;
            Apple best = null;
            float bestDistance = eatDistance;
            foreach (var apple in apples)
            {
                Vector3 offset = apple.root.position - head.position;
                offset.y = 0f;
                float distance = offset.magnitude;
                if (distance <= bestDistance) { best = apple; bestDistance = distance; }
            }
            return best;
        }

        bool IsHeadDown(Vector3 forward)
        {
            if (forward.sqrMagnitude < .0001f) return false;
            float pitchDown = Mathf.Asin(Mathf.Clamp(-forward.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            return pitchDown >= headDownAngle;
        }

        void Finish(Apple apple, Transform head)
        {
            Vector3 spot = apple.root.position;
            if (apple.fake)
            {
                var poopSource = applePrefab.transform.Find("PoopVisual");
                if (poopSource != null)
                {
                    var poop = Instantiate(poopSource.gameObject, spot, apple.root.rotation, transform);
                    poop.name = "Practice Poop";
                    poop.SetActive(true);
                    Destroy(poop, poopSeconds);
                }
                if (failureSound != null) AudioSource.PlayClipAtPoint(failureSound, spot);
            }
            else if (successSound != null)
            {
                AudioSource.PlayClipAtPoint(successSound, spot);
            }
            Respawn(apple, head);
        }

        /// <summary>Moves the apple to a free random spot on the ground and rolls real/fake again.</summary>
        void Respawn(Apple apple, Transform head)
        {
            apple.progress = 0f;
            apple.nextBite = 0f;
            apple.fake = Random.value < fakeChance;
            if (apple.bar != null) apple.bar.gameObject.SetActive(false);

            Vector3 best = transform.position;
            float bestScore = float.NegativeInfinity;
            for (int attempt = 0; attempt < 16; attempt++)
            {
                Vector3 local = new(Random.Range(-areaHalfExtents.x, areaHalfExtents.x), 0f,
                    Random.Range(-areaHalfExtents.y, areaHalfExtents.y));
                Vector3 candidate = transform.TransformPoint(local);
                if (!TryGround(candidate, out candidate)) continue;
                float score = Clearance(apple, candidate, head);
                if (score > bestScore) { bestScore = score; best = candidate; }
                if (score >= 0f) break;
            }
            apple.root.position = best + Vector3.up * apple.groundOffset;
            apple.root.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
        }

        /// <summary>Non-negative when the spot keeps the minimum spacing; higher is roomier.</summary>
        float Clearance(Apple self, Vector3 spot, Transform head)
        {
            float clearance = float.PositiveInfinity;
            foreach (var other in apples)
            {
                if (other == self) continue;
                clearance = Mathf.Min(clearance, Flat(other.root.position - spot) - minSpacing);
            }
            if (head != null) clearance = Mathf.Min(clearance, Flat(head.position - spot) - minDistanceFromPlayer);
            return float.IsPositiveInfinity(clearance) ? 0f : clearance;
        }

        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        bool TryGround(Vector3 point, out Vector3 ground)
        {
            var hits = Physics.RaycastAll(point + Vector3.up * 3f, Vector3.down, 8f, ~0, QueryTriggerInteraction.Ignore);
            float nearest = float.PositiveInfinity;
            ground = point;
            foreach (var hit in hits)
            {
                // Skip the player rig (its character collider) and anything else that moves.
                if (hit.collider.attachedRigidbody != null || hit.collider is CharacterController) continue;
                if (hit.collider.GetComponentInParent<ConnectionManager>() != null) continue;
                if (hit.distance < nearest) { nearest = hit.distance; ground = hit.point; }
            }
            return !float.IsPositiveInfinity(nearest);
        }

        void UpdateBar(Apple apple, Camera view)
        {
            if (apple.bar == null) return;
            bool show = apple.progress > 0.001f;
            if (apple.bar.gameObject.activeSelf != show) apple.bar.gameObject.SetActive(show);
            if (!show) return;
            if (apple.fill != null)
            {
                apple.fill.localScale = new Vector3(apple.fillWidth * apple.progress, apple.fill.localScale.y, apple.fill.localScale.z);
                apple.fill.localPosition = new Vector3(-apple.fillWidth * (1f - apple.progress) * .5f,
                    apple.fill.localPosition.y, apple.fill.localPosition.z);
            }
            if (view == null) return;
            Vector3 toCamera = view.transform.position - apple.bar.position;
            toCamera.y = 0f;
            // Quads face -Z; point their back away from the camera so the front is visible.
            if (toCamera.sqrMagnitude > .0001f) apple.bar.rotation = Quaternion.LookRotation(-toCamera.normalized, Vector3.up);
        }

        /// <summary>The head camera of the client being viewed (VR rig or VR preview camera).</summary>
        static Camera HeadCamera()
        {
            foreach (var client in ConnectionManager.Clients)
            {
                if (client == null || client.IsDesktop || !client.ViewSelected) continue;
                var camera = client.ViewCamera;
                if (camera != null) return camera;
            }
            return Camera.main;
        }
    }
}
