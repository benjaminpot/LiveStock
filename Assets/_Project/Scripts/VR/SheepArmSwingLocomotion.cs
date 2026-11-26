using Oculus.Interaction.Locomotion;
using UnityEngine;

namespace LiveStock.VR
{
    /// <summary>Steers the sheep toward a controller-selected point and walks it with alternating arm swings.</summary>
    [DefaultExecutionOrder(50)]
    [DisallowMultipleComponent]
    public sealed class SheepArmSwingLocomotion : MonoBehaviour
    {
        [Header("Rig")]
        [SerializeField] private OVRCameraRig cameraRig;
        [SerializeField] private FirstPersonLocomotor locomotor;
        [Tooltip("Meta controller interactors used to select ground points. Route their events away from teleport movement.")]
        [SerializeField] private TeleportInteractor[] destinationInteractors = System.Array.Empty<TeleportInteractor>();

        [Header("Arm Swing")]
        [Tooltip("Minimum forward or backward speed in meters per second for each hand.")]
        [SerializeField, Min(0f)] private float swingDeadZone = 0.16f;
        [Tooltip("Forward or backward hand speed in meters per second that requests full movement speed.")]
        [SerializeField, Min(0.01f)] private float fullSpeedSwing = 1.35f;
        [Tooltip("Both controllers must be at least this far below the headset, in meters.")]
        [SerializeField, Min(0f)] private float handsBelowHead = 0.25f;

        [Header("Swing Smoothing")]
        [Tooltip("Time constant in seconds for building movement from stronger swings. Higher values make starting gentler.")]
        [SerializeField, Min(0.01f)] private float swingBuildTime = 0.15f;
        [Tooltip("Brief time in seconds to keep the current effort when the hands pass through zero speed or lose their alternating rhythm.")]
        [SerializeField, Min(0f)] private float swingHoldTime = 0.12f;
        [Tooltip("Time constant in seconds for reducing swing effort. Higher values carry more momentum between swings and after stopping.")]
        [SerializeField, Min(0.01f)] private float swingReleaseTime = 0.35f;

        [Header("Movement")]
        [SerializeField, Min(0f)] private float maxSpeed = 2f;
        [Tooltip("Maximum rate of increase in movement speed, in meters per second squared.")]
        [SerializeField, Min(0.01f)] private float acceleration = 2.8f;
        [Tooltip("Maximum rate of decrease in movement speed, in meters per second squared. Also controls braking near the destination.")]
        [SerializeField, Min(0.01f)] private float deceleration = 3.8f;
        [Tooltip("Maximum rotation of the sheep and tracking origin in degrees per second.")]
        [SerializeField, Min(1f)] private float turnSpeed = 55f;
        [Tooltip("Horizontal distance from the destination at which to stop walking.")]
        [SerializeField, Min(0.05f)] private float arrivalRadius = 0.25f;

        private const float MinimumCoastEffort = 0.025f;
        private Vector3 destination;
        private bool hasDestination;
        private bool hasHandSample;
        private float previousLeftZ;
        private float previousRightZ;
        private float swing;
        private float swingHoldRemaining;
        private float speed;
        private Oculus.Interaction.Locomotion.CharacterController characterController;

        /// <summary>Provides the confirmed ground point for the destination marker.</summary>
        public bool TryGetDestination(out Vector3 point)
        {
            point = destination;
            return hasDestination;
        }

        /// <summary>Clears the previous scene's destination and momentum when the player changes stages.</summary>
        public void ClearDestination()
        {
            hasDestination = false;
            hasHandSample = false;
            swing = swingHoldRemaining = speed = 0f;
        }

        private void Awake()
        {
            characterController = locomotor.GetComponent<Oculus.Interaction.Locomotion.CharacterController>();
        }

        private void OnEnable()
        {
            foreach (TeleportInteractor interactor in destinationInteractors)
            {
                interactor.AcceptDestination += IsWalkableSurface;
                interactor.WhenLocomotionPerformed += SelectDestination;
            }
        }

        private void OnDisable()
        {
            foreach (TeleportInteractor interactor in destinationInteractors)
            {
                interactor.AcceptDestination -= IsWalkableSurface;
                interactor.WhenLocomotionPerformed -= SelectDestination;
            }

            hasHandSample = false;
            swing = swingHoldRemaining = speed = 0f;
        }

        /// <summary>Uses the locomotor's slope limit so cliffs cannot become walking destinations.</summary>
        private bool IsWalkableSurface(TeleportInteractable surface, Pose target)
        {
            return Vector3.Angle(Vector3.up, target.up) <= characterController.MaxSlopeAngle;
        }

        /// <summary>Uses Meta's confirmed ground hit as a destination for walking.</summary>
        private void SelectDestination(LocomotionEvent selection)
        {
            if (selection.Translation != LocomotionEvent.TranslationType.Absolute)
                return;

            destination = selection.Pose.position;
            hasDestination = true;
        }

        private void Update()
        {
            float deltaTime = Time.deltaTime;
            if (!hasDestination || deltaTime <= 0f)
                return;

            Vector3 toTarget = Vector3.ProjectOnPlane(destination - cameraRig.centerEyeAnchor.position, Vector3.up);
            float distance = toTarget.magnitude;
            float effort = SampleSwing(deltaTime);

            if (distance <= arrivalRadius || locomotor.IgnoringVelocity)
            {
                swing = swingHoldRemaining = speed = 0f;
                return;
            }

            UpdateSwingEffort(effort, deltaTime);

            Vector3 forward = Vector3.ProjectOnPlane(cameraRig.transform.forward, Vector3.up).normalized;
            float yaw = Vector3.SignedAngle(forward, toTarget, Vector3.up);
            float turn = Mathf.Clamp(yaw, -turnSpeed * deltaTime, turnSpeed * deltaTime);

            // Slow down near the point so the sheep can turn faster than the target bearing changes.
            float steeringSpeed = distance * turnSpeed * Mathf.Deg2Rad * 0.8f;
            float brakingSpeed = Mathf.Sqrt(2f * deceleration * (distance - arrivalRadius));
            float speedLimit = Mathf.Min(steeringSpeed, brakingSpeed);
            float requestedSpeed = Mathf.Min(maxSpeed * swing, speedLimit);
            speed = Mathf.MoveTowards(speed, requestedSpeed,
                (requestedSpeed > speed ? acceleration : deceleration) * deltaTime);

            float step = locomotor.IsGrounded ? Mathf.Min(speed, speedLimit) * deltaTime : 0f;
            var move = new LocomotionEvent(GetInstanceID(),
                new Pose(forward * step, Quaternion.AngleAxis(turn, Vector3.up)),
                step > 0.0001f ? LocomotionEvent.TranslationType.Relative : LocomotionEvent.TranslationType.None,
                LocomotionEvent.RotationType.Relative);
            if (step > 0.0001f || Mathf.Abs(turn) > 0.001f)
                locomotor.HandleLocomotionEvent(move);
        }

        /// <summary>Bridges brief gaps at arm reversals, then smoothly lets the swing effort fall to zero.</summary>
        private void UpdateSwingEffort(float effort, float deltaTime)
        {
            if (effort > 0f)
            {
                swingHoldRemaining = swingHoldTime;
            }
            else
            {
                // Only the portion of this frame after the hold expires contributes to the release.
                float heldTime = Mathf.Min(deltaTime, swingHoldRemaining);
                swingHoldRemaining -= heldTime;
                deltaTime -= heldTime;
            }

            float responseTime = effort > swing ? swingBuildTime : swingReleaseTime;
            swing = Mathf.Lerp(swing, effort, 1f - Mathf.Exp(-deltaTime / responseTime));
            if (effort <= 0f && swingHoldRemaining <= 0f && swing < MinimumCoastEffort)
                swing = 0f;
        }

        /// <summary>Measures alternating fore-aft hand motion in tracking space, independent of the headset yaw.</summary>
        private float SampleSwing(float deltaTime)
        {
            if (!OVRInput.GetControllerPositionTracked(OVRInput.Controller.LTouch)
                || !OVRInput.GetControllerPositionTracked(OVRInput.Controller.RTouch))
            {
                hasHandSample = false;
                return 0f;
            }

            Transform tracking = cameraRig.trackingSpace;
            Vector3 left = tracking.InverseTransformPoint(cameraRig.leftControllerAnchor.position);
            Vector3 right = tracking.InverseTransformPoint(cameraRig.rightControllerAnchor.position);
            float headY = tracking.InverseTransformPoint(cameraRig.centerEyeAnchor.position).y;
            bool canSample = hasHandSample && Mathf.Max(left.y, right.y) <= headY - handsBelowHead;
            float leftSpeed = (left.z - previousLeftZ) / deltaTime;
            float rightSpeed = (right.z - previousRightZ) / deltaTime;
            previousLeftZ = left.z;
            previousRightZ = right.z;
            hasHandSample = true;

            if (!canSample || leftSpeed * rightSpeed >= 0f)
                return 0f;

            float swingSpeed = Mathf.Min(Mathf.Abs(leftSpeed), Mathf.Abs(rightSpeed));
            return Mathf.InverseLerp(swingDeadZone, Mathf.Max(swingDeadZone + 0.01f, fullSpeedSwing), swingSpeed);
        }
    }
}
