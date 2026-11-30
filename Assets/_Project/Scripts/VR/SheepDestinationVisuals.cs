using Oculus.Interaction;
using Oculus.Interaction.Locomotion;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiveStock.VR
{
    /// <summary>Draws Meta's controller aim and keeps a visible marker at the confirmed walking destination.</summary>
    [DisallowMultipleComponent]
    public sealed class SheepDestinationVisuals : MonoBehaviour
    {
        [SerializeField] private SheepArmSwingLocomotion locomotion;
        [SerializeField] private TeleportInteractor[] interactors;
        [Tooltip("Use an opaque URP Unlit material so the arc and markers are visible in both eyes.")]
        [SerializeField] private Material lineMaterial;

        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly Color ValidColor = new Color(0.1f, 0.95f, 1f);
        private static readonly Color InvalidColor = new Color(1f, 0.25f, 0.1f);
        private static readonly Color DestinationColor = new Color(1f, 0.8f, 0.1f);
        private const int RingSegments = 40;

        private LineRenderer[] arcs;
        private LineRenderer[] previews;
        private LineRenderer destination;
        private MaterialPropertyBlock lineProperties;

        private void Awake()
        {
            lineProperties = new MaterialPropertyBlock();
            arcs = new LineRenderer[interactors.Length];
            previews = new LineRenderer[interactors.Length];
            for (int i = 0; i < interactors.Length; i++)
            {
                arcs[i] = CreateLine($"Aim Arc {i + 1}", 0.025f, false);
                previews[i] = CreateLine($"Aim Point {i + 1}", 0.035f, true);
                SetColor(previews[i], ValidColor);
            }

            destination = CreateLine("Confirmed Destination", 0.045f, true);
            SetColor(destination, DestinationColor);
        }

        private void LateUpdate()
        {
            for (int i = 0; i < interactors.Length; i++)
            {
                TeleportInteractor aim = interactors[i];
                bool aiming = locomotion.DestinationSteeringEnabled && aim.isActiveAndEnabled
                    && aim.State != InteractorState.Disabled;
                arcs[i].enabled = aiming;
                bool valid = aiming && aim.HasValidDestination();
                previews[i].enabled = valid;
                if (!aiming)
                    continue;

                DrawArc(arcs[i], aim, valid);
                SetColor(arcs[i], valid ? ValidColor : InvalidColor);
                if (valid)
                    DrawRing(previews[i], aim.ArcEnd.Point, aim.ArcEnd.Normal, 0.25f);
            }

            destination.enabled = locomotion.TryGetDestination(out Vector3 point);
            if (destination.enabled)
                DrawRing(destination, point, Vector3.up, 0.32f);
        }

        private void OnDisable()
        {
            foreach (LineRenderer line in arcs)
                line.enabled = false;
            foreach (LineRenderer line in previews)
                line.enabled = false;
            destination.enabled = false;
        }

        /// <summary>Draws the SDK arc up to the segment containing the ground hit.</summary>
        private static void DrawArc(LineRenderer line, TeleportInteractor aim, bool valid)
        {
            var path = aim.TeleportArc;
            int count = path.PointsCount;
            Vector3 end = aim.ArcEnd.Point;
            if (valid)
            {
                float closest = float.PositiveInfinity;
                Vector3 previous = path.PointAtIndex(0);
                for (int i = 1; i < path.PointsCount; i++)
                {
                    Vector3 current = path.PointAtIndex(i);
                    Vector3 segment = current - previous;
                    float along = Mathf.Clamp01(Vector3.Dot(end - previous, segment)
                        / Mathf.Max(segment.sqrMagnitude, 0.000001f));
                    float distance = (end - (previous + segment * along)).sqrMagnitude;
                    if (distance < closest)
                    {
                        closest = distance;
                        count = i + 1;
                    }
                    previous = current;
                }
            }

            line.positionCount = count;
            for (int i = 0; i < count; i++)
                line.SetPosition(i, valid && i == count - 1 ? end : path.PointAtIndex(i));
        }

        /// <summary>Offsets the ring from the surface to avoid flicker where it touches the ground.</summary>
        private static void DrawRing(LineRenderer line, Vector3 center, Vector3 normal, float radius)
        {
            Quaternion rotation = Quaternion.FromToRotation(Vector3.up, normal);
            center += normal * 0.035f;
            for (int i = 0; i < RingSegments; i++)
            {
                float angle = 2f * Mathf.PI * i / RingSegments;
                var offset = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                line.SetPosition(i, center + rotation * offset);
            }
        }

        private LineRenderer CreateLine(string objectName, float width, bool loop)
        {
            var lineObject = new GameObject(objectName);
            lineObject.transform.SetParent(transform, false);
            var line = lineObject.AddComponent<LineRenderer>();
            line.sharedMaterial = lineMaterial;
            line.useWorldSpace = true;
            line.widthMultiplier = width;
            line.loop = loop;
            line.positionCount = loop ? RingSegments : 0;
            line.numCapVertices = 3;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.enabled = false;
            return line;
        }

        private void SetColor(LineRenderer line, Color color)
        {
            lineProperties.SetColor(BaseColor, color);
            line.SetPropertyBlock(lineProperties);
        }
    }
}
