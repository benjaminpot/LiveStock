using System;
using Oculus.Interaction;
using Oculus.Interaction.Locomotion;
using UnityEngine;

namespace LiveStock.VR
{
    /// <summary>Walks the sheep with alternating arm swings and optionally steers toward a selected point.</summary>
    [DefaultExecutionOrder(50)]
    [DisallowMultipleComponent]
    public sealed class SheepArmSwingLocomotion : MonoBehaviour
    {
        [Header("Rig")]
        [SerializeField] private OVRCameraRig cameraRig;
        [SerializeField] private FirstPersonLocomotor locomotor;
        [Tooltip("Meta controller interactors used to select ground points. Route their events away from teleport movement.")]
        [SerializeField] private TeleportInteractor[] destinationInteractors = System.Array.Empty<TeleportInteractor>();

        [Header("Movement Mode")]
        [Tooltip("Enable forward-stick targeting and automatic steering toward a selected point. Leave this off to walk freely with arm swings and thumbstick turning.")]
        [SerializeField] private bool useDestinationSteering;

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
        [Tooltip("Maximum body rotation in degrees per second while holding the thumbstick left or right.")]
        [SerializeField, Min(1f)] private float thumbstickTurnSpeed = 55f;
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
        private ThumbstickAim[] thumbstickAims;
        private Vector3 groundVelocity;
        private float pendingJumpVelocity;
        private float temporarySpeedMultiplier = 1f;

        /// <summary>Applies a temporary speed cap multiplier (sprints above 1, audience slowdowns below 1) without changing steering or normal Run/Crouch input.</summary>
        public void SetTemporarySpeedMultiplier(float multiplier) => temporarySpeedMultiplier = Mathf.Max(0.1f, multiplier);

        private float spectatorMaxSpeed;

        /// <summary>Local-only spectator speed cap (m/s) that replaces the server tuning; 0 restores normal play.</summary>
        public void SetSpectatorMaxSpeed(float metersPerSecond) => spectatorMaxSpeed = Mathf.Max(0f, metersPerSecond);

        private bool hasPrefabTuning;
        private float prefabMaxSpeed, prefabAcceleration, prefabDeceleration, prefabTurnSpeed, prefabThumbstickTurnSpeed;

        /// <summary>
        /// Applies the Server's server_config.yml player tuning. A value of zero or less keeps this prefab's
        /// Inspector value, so a server without a config leaves the client unchanged.
        /// </summary>
        public void SetServerTuning(float serverMaxSpeed, float serverAcceleration, float serverDeceleration, float serverTurnSpeed)
        {
            if (!hasPrefabTuning)
            {
                hasPrefabTuning = true;
                prefabMaxSpeed = maxSpeed;
                prefabAcceleration = acceleration;
                prefabDeceleration = deceleration;
                prefabTurnSpeed = turnSpeed;
                prefabThumbstickTurnSpeed = thumbstickTurnSpeed;
            }
            maxSpeed = serverMaxSpeed > 0f ? serverMaxSpeed : prefabMaxSpeed;
            acceleration = serverAcceleration > 0f ? serverAcceleration : prefabAcceleration;
            deceleration = serverDeceleration > 0f ? serverDeceleration : prefabDeceleration;
            turnSpeed = serverTurnSpeed > 0f ? serverTurnSpeed : prefabTurnSpeed;
            thumbstickTurnSpeed = serverTurnSpeed > 0f ? serverTurnSpeed : prefabThumbstickTurnSpeed;
        }

        /// <summary>Whether forward-stick aiming and destination steering are enabled.</summary>
        public bool DestinationSteeringEnabled => useDestinationSteering;

        /// <summary>Provides the confirmed ground point for the destination marker.</summary>
        public bool TryGetDestination(out Vector3 point)
        {
            point = destination;
            return useDestinationSteering && hasDestination;
        }

        /// <summary>Clears the previous scene's destination and momentum when the player changes stages.</summary>
        public void ClearDestination()
        {
            temporarySpeedMultiplier = 1f;
            hasDestination = false;
            hasHandSample = false;
            swing = swingHoldRemaining = speed = 0f;
            groundVelocity = Vector3.zero;
            pendingJumpVelocity = 0f;
        }

        /// <summary>
        /// Instantly moves the player's feet to a server-chosen point (admin rescue). Uses the locomotor's
        /// absolute teleport so the character controller, player origin and falling velocity reset together.
        /// </summary>
        public void TeleportTo(Vector3 feet, Quaternion rotation)
        {
            ClearDestination();
            if (locomotor == null || !locomotor.isActiveAndEnabled)
            {
                transform.SetPositionAndRotation(feet, rotation);
                return;
            }
            locomotor.Velocity = Vector3.zero;
            locomotor.HandleLocomotionEvent(new LocomotionEvent(GetInstanceID(), new Pose(feet, rotation),
                LocomotionEvent.TranslationType.Absolute, LocomotionEvent.RotationType.Absolute));
        }

        private void Awake()
        {
            characterController =locomotor.GetComponent<Oculus.Interaction.Locomotion.CharacterController>();
            thumbstickAims = Array.ConvertAll(destinationInteractors, interactor => new ThumbstickAim(interactor));
        }

        private void OnEnable()
        {
            locomotor.WhenLocomotionEventHandled += RememberJump;
            foreach (TeleportInteractor interactor in destinationInteractors)
            {
                interactor.AcceptDestination += IsWalkableSurface;
                interactor.WhenLocomotionPerformed += SelectDestination;
            }
        }

        private void OnDisable()
        {
            locomotor.WhenLocomotionEventHandled -= RememberJump;
            foreach (TeleportInteractor interactor in destinationInteractors)
            {
                interactor.AcceptDestination -= IsWalkableSurface;
                interactor.WhenLocomotionPerformed -= SelectDestination;
            }

            hasHandSample = false;
            swing = swingHoldRemaining = speed = 0f;
            groundVelocity = Vector3.zero;
            pendingJumpVelocity = 0f;
            temporarySpeedMultiplier = 1f;
            foreach (ThumbstickAim aim in thumbstickAims)
                aim.Reset();
        }

        /// <summary>Uses the locomotor's slope limit so cliffs cannot become walking destinations.</summary>
        private bool IsWalkableSurface(TeleportInteractable surface, Pose target)
        {
            return useDestinationSteering && Vector3.Angle(Vector3.up, target.up) <= characterController.MaxSlopeAngle;
        }

        /// <summary>Uses Meta's confirmed ground hit as a destination for walking.</summary>
        private void SelectDestination(LocomotionEvent selection)
        {
            if (!useDestinationSteering || selection.Translation != LocomotionEvent.TranslationType.Absolute)
                return;

            destination = selection.Pose.position;
            hasDestination = true;
        }

        private void Update()
        {
            if (!useDestinationSteering)
                hasDestination = false;

            float manualTurn = 0f;
            foreach (ThumbstickAim aim in thumbstickAims)
            {
                // Spectating blocks every interactor (teleport included); its stick still turns the view.
                float turnInput = aim.Sample(useDestinationSteering, spectatorMaxSpeed > 0f);
                if (Mathf.Abs(turnInput) > Mathf.Abs(manualTurn))
                    manualTurn = turnInput;
            }

            float deltaTime = Time.deltaTime;
            if (deltaTime <= 0f || locomotor.IgnoringVelocity)
            {
                groundVelocity = Vector3.zero;
                swing = swingHoldRemaining = speed = 0f;
                return;
            }

            Vector3 forward = Vector3.ProjectOnPlane(cameraRig.transform.forward, Vector3.up).normalized;
            float turn = manualTurn * thumbstickTurnSpeed * deltaTime;
            float speedLimit = spectatorMaxSpeed > 0f ? spectatorMaxSpeed
                : useDestinationSteering
                ? GetDestinationSpeedLimit(forward, deltaTime, manualTurn == 0f, ref turn) * temporarySpeedMultiplier
                : maxSpeed * temporarySpeedMultiplier;
            UpdateGroundVelocity(forward, speedLimit, deltaTime);

            // An ascending jump already owns the vertical motion. Relative translation would zero it.
            float step = locomotor.IsGrounded && locomotor.Velocity.y <= 0f
                ? groundVelocity.magnitude * deltaTime : 0f;
            if (step > 0.0001f || Mathf.Abs(turn) > 0.001f)
            {
                var move = new LocomotionEvent(GetInstanceID(),
                    new Pose(forward * step, Quaternion.AngleAxis(turn, Vector3.up)),
                    step > 0.0001f ? LocomotionEvent.TranslationType.Relative : LocomotionEvent.TranslationType.None,
                    LocomotionEvent.RotationType.Relative);
                locomotor.HandleLocomotionEvent(move);
            }
        }

        /// <summary>Slows the sheep near its destination and lets thumbstick turning override automatic steering.</summary>
        private float GetDestinationSpeedLimit(Vector3 forward, float deltaTime, bool steerToDestination, ref float turn)
        {
            if (!hasDestination)
                return 0f;

            Vector3 toTarget = Vector3.ProjectOnPlane(destination - cameraRig.centerEyeAnchor.position, Vector3.up);
            float distance = toTarget.magnitude;

            if (distance <= arrivalRadius)
                return 0f;

            if (steerToDestination)
            {
                float yaw = Vector3.SignedAngle(forward, toTarget, Vector3.up);
                turn = Mathf.Clamp(yaw, -turnSpeed * deltaTime, turnSpeed * deltaTime);
            }

            // Slow down near the point so the sheep can turn faster than the target bearing changes.
            float steeringSpeed = distance * turnSpeed * Mathf.Deg2Rad * 0.8f;
            float brakingSpeed = Mathf.Sqrt(2f * deceleration * (distance - arrivalRadius));
            return Mathf.Min(steeringSpeed, brakingSpeed);
        }

        /// <summary>Applies the same arm-swing acceleration and coasting in either movement mode.</summary>
        private void UpdateGroundVelocity(Vector3 forward, float speedLimit, float deltaTime)
        {
            if (speedLimit <= 0f)
            {
                hasHandSample = false;
                swing = swingHoldRemaining = speed = 0f;
                groundVelocity = Vector3.zero;
                return;
            }

            UpdateSwingEffort(SampleSwing(deltaTime), deltaTime);
            float fullSpeed = spectatorMaxSpeed > 0f ? spectatorMaxSpeed : maxSpeed * temporarySpeedMultiplier;
            float requestedSpeed = Mathf.Min(fullSpeed * swing, speedLimit);
            speed = Mathf.MoveTowards(speed, requestedSpeed,
                (requestedSpeed > speed ? acceleration : deceleration) * deltaTime);
            groundVelocity = forward * Mathf.Min(speed, speedLimit);
        }

        /// <summary>Captures a grounded Meta jump before any queued walking step can clear its impulse.</summary>
        private void RememberJump(LocomotionEvent actionEvent, Pose pose)
        {
            if (locomotor.IsGrounded && locomotor.Velocity.y > 0f
                && LocomotionActionsBroadcaster.TryGetLocomotionActions(actionEvent, out var action)
                && action == LocomotionActionsBroadcaster.LocomotionAction.Jump)
                pendingJumpVelocity = locomotor.Velocity.y;
        }

        private void LateUpdate()
        {
            if (pendingJumpVelocity <= 0f)
                return;

            // Meta processes queued relative steps in LateUpdate before this component (execution order 50).
            Vector3 velocity = locomotor.Velocity;
            if (locomotor.IsGrounded && velocity.y <= 0f)
                velocity.y = pendingJumpVelocity;
            velocity.x = groundVelocity.x;
            velocity.z = groundVelocity.z;
            locomotor.Velocity = velocity;
            pendingJumpVelocity = 0f;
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

        /// <summary>Starts Meta aim with a forward push and handles sideways input as manual turning.</summary>
        private sealed class ThumbstickAim : IActiveState, ISelector
        {
            private const float AimThreshold = 0.5f;
            private const float CenterThreshold = 0.25f;
            private readonly TeleportInteractor interactor;
            private readonly ControllerAxis2D stick;
            private bool connected;
            private bool confirming;
            private bool waitForCenter;

            public ThumbstickAim(TeleportInteractor interactor)
            {
                this.interactor = interactor;
                stick = interactor.GetComponent<ControllerAxis2D>();
            }

            public bool Active { get; private set; }
            public event Action WhenSelected;
            public event Action WhenUnselected;

            public float Sample(bool allowAim, bool turnWhenDisabled = false)
            {
                if (!interactor.isActiveAndEnabled)
                {
                    Reset();
                    return turnWhenDisabled && stick != null && interactor.gameObject.activeInHierarchy
                        ? TurnOnly(stick.Value()) : 0f;
                }

                // Inactive controller groups may initialize later than the sheep's own Awake.
                if (!connected)
                {
                    interactor.InjectOptionalActiveState(this);
                    interactor.InjectSelector(this);
                    connected = true;
                }

                return UpdateInput(stick.Value(), allowAim);
            }

            /// <summary>Left/right stick deflection as a turn rate, with the same dead zone as normal play.</summary>
            private static float TurnOnly(Vector2 input)
            {
                float lateral = Mathf.Abs(input.x);
                if (lateral < CenterThreshold || lateral <= Mathf.Abs(input.y)) return 0f;
                return Mathf.Sign(input.x) * Mathf.InverseLerp(CenterThreshold, 1f, lateral);
            }

            private float UpdateInput(Vector2 input, bool allowAim)
            {
                if (confirming || !allowAim)
                    Reset();
                bool centered = Mathf.Max(Mathf.Abs(input.x), Mathf.Abs(input.y)) < CenterThreshold;
                if (allowAim && input.y <= -AimThreshold)
                {
                    Active = false;
                    waitForCenter = true;
                    return 0f;
                }

                if (waitForCenter)
                {
                    waitForCenter = !centered;
                    return 0f;
                }

                if (centered)
                {
                    if (Active)
                    {
                        confirming = true;
                        WhenSelected?.Invoke();
                    }
                    return 0f;
                }

                float lateral = Mathf.Abs(input.x);
                if (lateral > Mathf.Abs(input.y))
                {
                    Active = false;
                    return Mathf.Sign(input.x) * Mathf.InverseLerp(CenterThreshold, 1f, lateral);
                }

                Active |= allowAim && input.y >= AimThreshold;
                return 0f;
            }

            public void Reset()
            {
                if (confirming)
                    WhenUnselected?.Invoke();
                Active = confirming = waitForCenter = false;
            }
        }
    }
}
