
using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(PlayerInput))]
public class PlayerMovement : MonoBehaviour
{
    public enum PostureState
    {
        Standing,
        EnteringCrouch,
        Crouched,
        ExitingCrouch
    }

    [Header("References")]
    [SerializeField] private Transform cameraTransform;
    private ThirdPersonCamera lockCamera;
    internal CombatHealth CombatTarget => IsLockedOn && lockCamera.LockTarget != null
        ? lockCamera.LockTarget.GetComponentInParent<CombatHealth>() : null;
    public bool IsLockedOn => lockCamera != null && lockCamera.IsLockedOn;

    private Vector3 LockFacingDirection()
    {
        Transform selected = lockCamera != null ? lockCamera.LockTarget : null;
        if (selected == null) return Vector3.zero;
        Vector3 delta = selected.position - transform.position;
        delta.y = 0f;
        return delta.sqrMagnitude > 0.001f ? delta.normalized : Vector3.zero;
    }

    [Header("Movement")]
    [SerializeField] private float walkSpeed = 2f;
    [SerializeField] private float runSpeed = 4.5f;
    [SerializeField] private float sprintSpeed = 7f;
    [SerializeField] private float rotationSpeed = 12f;

    [Header("Standing Locomotion Response")]
    [SerializeField, Min(0.01f)] private float walkAccelerationTime = 0.20f;
    [SerializeField, Min(0.01f)] private float jogAccelerationTime = 0.18f;
    [SerializeField, Min(0.01f)] private float sprintAccelerationTime = 0.25f;
    [SerializeField, Min(0.01f)] private float stoppingTime = 0.18f;
    [SerializeField, Min(0.01f)] private float walkStopTime = 0.25f;
    [SerializeField, Min(0.01f)] private float jogStopTime = 0.30f;
    [SerializeField, Min(0.01f)] private float sprintStopTime = 0.35f;
    [SerializeField, Min(0.01f)] private float combatStopTime = 0.22f;
    private float stopStartSpeed;
    private float stopElapsed;
    private float stopDuration;
    private float locomotionSpeed;
    private float locomotionTarget;
    private float locomotionRate;
    private Vector3 locomotionDirection;
    [SerializeField, Min(0.01f)] private float combatDirectionSmoothTime = 0.12f;
    private Vector3 combatVelocityResponse;
    private bool combatDirectionTracking;

    private void ResetLocomotionResponse()
    {
        stopStartSpeed = 0f;
        stopElapsed = 0f;
        stopDuration = 0f;
        locomotionSpeed = 0f;
        locomotionTarget = 0f;
        locomotionRate = 0f;
        locomotionDirection = Vector3.zero;
        combatVelocityResponse = Vector3.zero;
        combatDirectionTracking = false;
    }

    [Header("Combat Movement")]
    [SerializeField, Min(0.1f)] private float combatMoveSpeed = 2f;

    [Header("Player Body Collision")]
    [SerializeField, Min(0f)] private float playerBodyPadding = 0.035f;
    [SerializeField, Min(0.1f)] private float playerSeparationSpeed = 3f;
    private PlayerCombat combat;
    [SerializeField, Min(0.01f)] private float attackLookSmoothTime = 0.10f;
    [SerializeField, Range(0.1f, 1f)] private float attackTurnMultiplier = 0.65f;
    private float attackLookYaw, attackLookVelocity;
    private bool attackLookTracking;

    public float WalkSpeed => walkSpeed;
    public float JogSpeed => runSpeed;
    public float SprintSpeed => sprintSpeed;
    public float CrouchSpeed => crouchSpeed;
    public float CrouchHeight => crouchHeight;
    public float HardLandingThreshold => hardLandingThreshold;

    public float CombatMoveSpeed => Mathf.Max(0.1f, combatMoveSpeed * 0.7f);
    public float CombatJogSpeed => Mathf.Max(CombatMoveSpeed + 0.01f, runSpeed);

    private static Vector3 CombatDirection(Vector2 input, Vector3 planarForward)
    {
        // An orthonormal camera basis preserves the stick radius even with camera roll.
        Vector2 stick = Vector2.ClampMagnitude(input, 1f);
        return planarForward * stick.y + Vector3.Cross(Vector3.up, planarForward) * stick.x;
    }

    public Vector3 GetCameraRelativeDodgeDirection()
    {
        Vector2 input = moveAction != null ? Vector2.ClampMagnitude(moveAction.ReadValue<Vector2>(), 1f) : Vector2.zero;
        if (input.sqrMagnitude < 0.01f) return -transform.forward;
        Transform basis = cameraTransform != null ? cameraTransform :
            playerInput != null && playerInput.camera != null ? playerInput.camera.transform : transform;
        Vector3 forward = Vector3.ProjectOnPlane(basis.forward, Vector3.up).normalized;
        Vector3 right = Vector3.ProjectOnPlane(basis.right, Vector3.up).normalized;
        Vector3 lockForward = LockFacingDirection();
        if (lockForward.sqrMagnitude > 0.001f)
        {
            forward = lockForward;
            right = new Vector3(forward.z, 0f, -forward.x);
        }
        Vector3 direction = forward * input.y + right * input.x;
        return direction.sqrMagnitude < 0.001f ? -transform.forward : direction.normalized;
    }
    public Vector3 HorizontalVelocity { get; private set; }
    public bool CombatMovementActive { get; private set; }

    [Header("Crouch")]
    [SerializeField] private float crouchSpeed = 1.5f;
    [SerializeField] private float crouchHeight = 1.2f;
    [SerializeField] private float enterCrouchDuration = 0.65f;
    [SerializeField] private float exitCrouchDuration = 0.60f;
    [SerializeField] private LayerMask obstructionMask = ~0;

    [Header("Jump and Gravity")]
    [SerializeField] private float jumpHeight = 1.2f;
    [SerializeField] private float gravity = -20f;

    [Header("Ground Adhesion")]
    [SerializeField] private float groundStickVelocity = 2f;
    [SerializeField] private float groundSnapDistance = 0.3f;
    [SerializeField] private float groundSnapSpeed = 12f;
    [SerializeField] private LayerMask groundMask = ~0;
    public LayerMask GroundMask => groundMask;

    [Header("Fall Detection")]
    [SerializeField, Min(0f)]
    private float fallGracePeriod = 0.25f;

    [Header("Hard Landing Recovery")]
    [SerializeField] private float hardLandingThreshold = 10f;
    [SerializeField] private float hardLandingRecoveryDuration = 1.05f;

    private CharacterController controller;
    private PlayerInput playerInput;

    private InputAction moveAction;
    private InputAction jumpAction;
    private InputAction sprintAction;
    private InputAction toggleWalkAction;
    private InputAction crouchAction;

    private float verticalVelocity;
    private bool walking;
    private bool gamepadSprinting;

    private float standingHeight;
    private Vector3 standingCenter;
    private float standingStepOffset;

    private float postureElapsed;
    private float postureStartAmount;
    private float hardLandingRecoveryRemaining;

    private bool trackingAirborne;
    private bool confirmedAirborne;
    private bool groundingInitialized;
    private float airborneTime;
    private float airborneStartHeight;

    private readonly RaycastHit[] groundHits = new RaycastHit[32];

    public PostureState CurrentPosture { get; private set; }
        = PostureState.Standing;

    public float CrouchAmount { get; private set; }

    public bool IsCrouching =>
        CurrentPosture == PostureState.EnteringCrouch ||
        CurrentPosture == PostureState.Crouched;

    public bool IsPostureTransitioning =>
        CurrentPosture == PostureState.EnteringCrouch ||
        CurrentPosture == PostureState.ExitingCrouch;

    public bool IsPhysicallyGrounded { get; private set; }
    public bool IsGrounded { get; private set; } = true;

    public float VerticalVelocity => verticalVelocity;
    public float HorizontalSpeed { get; private set; }
    public float LandingImpactSpeed { get; private set; }
    public bool IsMovingJump { get; private set; }

    public uint JumpSequence { get; private set; }
    public uint LandingSequence { get; private set; }
    public uint ShortLandingSequence { get; private set; }

    [SerializeField] private float shortLandingMinimumDrop = 0.3f;
    [SerializeField] private float fallAnimationMinimumDrop = 1.5f;

    public bool IsRecoveringFromHardLanding =>
        hardLandingRecoveryRemaining > 0f;

    public float HardLandingRecoveryRemaining =>
        hardLandingRecoveryRemaining;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        playerInput = GetComponent<PlayerInput>();
        combat = GetComponent<PlayerCombat>();

        standingHeight = controller.height;
        standingCenter = controller.center;
        standingStepOffset = controller.stepOffset;
    }

    private void Start()
    {
        moveAction = playerInput.actions.FindAction(
            "Gameplay/Move", true);

        jumpAction = playerInput.actions.FindAction(
            "Gameplay/Jump", true);

        sprintAction = playerInput.actions.FindAction(
            "Gameplay/Sprint", true);

        toggleWalkAction = playerInput.actions.FindAction(
            "Gameplay/ToggleWalk", true);

        crouchAction = playerInput.actions.FindAction(
            "Gameplay/Crouch", true);

        if (cameraTransform == null &&
            playerInput.camera != null)
        {
            cameraTransform = playerInput.camera.transform;
        }
        lockCamera = cameraTransform != null ? cameraTransform.GetComponent<ThirdPersonCamera>() : null;
    }

    private void OnDisable()
    {
        if (combat != null) { combat.CancelTurn(); combat.ReportSprintIntent(false); }
        attackLookTracking = false;
        attackLookVelocity = 0f;
        ResetLocomotionResponse();
        gamepadSprinting = false;
        hardLandingRecoveryRemaining = 0f;

        trackingAirborne = false;
        confirmedAirborne = false;
        groundingInitialized = false;
        airborneTime = 0f;

        IsGrounded = true;
        IsPhysicallyGrounded = false;

        CurrentPosture = PostureState.Standing;
        CrouchAmount = 0f;
        postureElapsed = 0f;
        postureStartAmount = 0f;

        HorizontalSpeed = 0f;
        HorizontalVelocity = Vector3.zero;
        CombatMovementActive = false;
        verticalVelocity = 0f;
        LandingImpactSpeed = 0f;
        IsMovingJump = false;

        if (controller != null)
        {
            controller.height = standingHeight;
            controller.center = standingCenter;
            controller.stepOffset = standingStepOffset;
        }
    }

    // NetworkTransform is owner-authoritative, so remote capsules can move
    // independently of physics simulation. Sweep each locally controlled
    // capsule against the current positions of every other player body.
    // This covers normal movement, attack lunges, quicksteps and dodge rolls.
    private Vector3 ResolvePlayerBodyMotion(Vector3 desired, float dt)
    {
        if (controller == null || !controller.enabled) return desired;

        Vector3 horizontal = new Vector3(desired.x, 0f, desired.z);
        Vector3 center = transform.TransformPoint(controller.center);
        Vector3 scale = transform.lossyScale;
        float radius = controller.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float halfHeight = controller.height * Mathf.Abs(scale.y) * 0.5f;
        Vector3 correction = Vector3.zero;

        // Gently separate existing overlaps caused by spawning or delayed
        // network interpolation. CharacterController.Move still handles walls.
        foreach (PlayerOwnership other in PlayerOwnership.ActivePlayers)
        {
            if (other == null || other.gameObject == gameObject) continue;
            CharacterController body = other.BodyController;
            if (body == null || !body.enabled || !body.gameObject.activeInHierarchy) continue;
            Vector3 otherScale = body.transform.lossyScale;
            float otherHalf = body.height * Mathf.Abs(otherScale.y) * 0.5f;
            Vector3 otherCenter = body.transform.TransformPoint(body.center);
            if (Mathf.Abs(center.y - otherCenter.y) >= halfHeight + otherHalf - 0.08f) continue;
            float clearance = radius + body.radius *
                Mathf.Max(Mathf.Abs(otherScale.x), Mathf.Abs(otherScale.z)) + playerBodyPadding;
            Vector3 offset = center + correction - otherCenter;
            offset.y = 0f;
            float distance = offset.magnitude;
            if (distance >= clearance) continue;
            Vector3 outward = distance > 0.0001f ? offset / distance : transform.right;
            correction += outward * Mathf.Min(clearance - distance,
                Mathf.Max(0.04f, playerSeparationSpeed * dt));
        }

        Vector3 traveled = Vector3.zero;
        Vector3 remaining = horizontal;
        for (int pass = 0; pass < 3 && remaining.sqrMagnitude > 0.0000001f; pass++)
        {
            float nearest = 1f;
            Vector3 normal = Vector3.zero;
            bool collided = false;
            foreach (PlayerOwnership other in PlayerOwnership.ActivePlayers)
            {
                if (other == null || other.gameObject == gameObject) continue;
                CharacterController body = other.BodyController;
                if (body == null || !body.enabled || !body.gameObject.activeInHierarchy) continue;
                Vector3 otherScale = body.transform.lossyScale;
                Vector3 otherCenter = body.transform.TransformPoint(body.center);
                float otherHalf = body.height * Mathf.Abs(otherScale.y) * 0.5f;
                if (Mathf.Abs(center.y + desired.y - otherCenter.y) >=
                    halfHeight + otherHalf - 0.08f) continue;

                float clearance = radius + body.radius *
                    Mathf.Max(Mathf.Abs(otherScale.x), Mathf.Abs(otherScale.z)) + playerBodyPadding;
                Vector3 offset = center + correction + traveled - otherCenter;
                offset.y = 0f;
                float approach = Vector3.Dot(offset, remaining);
                if (approach >= -0.000001f) continue;
                float a = Vector3.Dot(remaining, remaining);
                float c = Vector3.Dot(offset, offset) - clearance * clearance;
                float t = 0f;
                if (c > 0f)
                {
                    float discriminant = approach * approach - a * c;
                    if (discriminant < 0f) continue;
                    t = (-approach - Mathf.Sqrt(discriminant)) / a;
                    if (t < 0f || t > nearest) continue;
                }
                Vector3 atContact = offset + remaining * t;
                if (atContact.sqrMagnitude < 0.000001f) atContact = -remaining;
                if (t < nearest)
                {
                    nearest = t;
                    normal = atContact.normalized;
                    collided = true;
                }
            }

            if (!collided) { traveled += remaining; break; }
            float stopAt = Mathf.Max(0f, nearest - 0.002f);
            traveled += remaining * stopAt;
            remaining *= 1f - stopAt;
            float inward = Vector3.Dot(remaining, normal);
            if (inward < 0f) remaining -= normal * inward;
        }

        Vector3 planar = correction + traveled;
        return new Vector3(planar.x, desired.y, planar.z);
    }

    private bool IsIgnoredCollider(Collider hit)
    {
        if (hit == null || hit == controller)
            return true;

        if (hit.transform == transform ||
            hit.transform.IsChildOf(transform))
            return true;

        if (Physics.GetIgnoreLayerCollision(
            gameObject.layer,
            hit.gameObject.layer))
            return true;

        if (Physics.GetIgnoreCollision(controller, hit))
            return true;

        return false;
    }

    private float GetCrouchHeight()
    {
        return Mathf.Clamp(
            crouchHeight,
            controller.radius * 2f,
            standingHeight);
    }

    private float GetHeightForAmount(float amount)
    {
        return Mathf.Lerp(
            standingHeight,
            GetCrouchHeight(),
            Mathf.Clamp01(amount));
    }

    private bool CanExpandToHeight(float targetHeight)
    {
        if (targetHeight <= controller.height + 0.001f)
            return true;

        float radius = controller.radius;

        Vector3 currentUpperLocal =
            controller.center +
            Vector3.up *
            (controller.height * 0.5f - radius);

        Vector3 targetCenter = standingCenter;

        targetCenter.y -=
            (standingHeight - targetHeight) * 0.5f;

        Vector3 targetUpperLocal =
            targetCenter +
            Vector3.up *
            (targetHeight * 0.5f - radius);

        Vector3 currentUpper =
            transform.TransformPoint(currentUpperLocal);

        Vector3 targetUpper =
            transform.TransformPoint(targetUpperLocal);

        Vector3 scale = transform.lossyScale;

        float worldRadius = radius *
            Mathf.Max(
                Mathf.Abs(scale.x),
                Mathf.Abs(scale.z));

        float clearanceRadius = Mathf.Max(
            0.01f,
            worldRadius - 0.01f);

        Collider[] hits = Physics.OverlapCapsule(
            currentUpper,
            targetUpper,
            clearanceRadius,
            obstructionMask,
            QueryTriggerInteraction.Ignore);

        foreach (Collider hit in hits)
        {
            if (!IsIgnoredCollider(hit))
                return false;
        }

        return true;
    }

    private bool TryGetWalkableGround(
        float maximumDistance,
        out float groundDistance)
    {
        groundDistance = float.PositiveInfinity;

        Vector3 scale = transform.lossyScale;

        float worldRadius = controller.radius *
            Mathf.Max(
                Mathf.Abs(scale.x),
                Mathf.Abs(scale.z));

        float worldHalfHeight =
            controller.height * 0.5f *
            Mathf.Abs(scale.y);

        Vector3 worldCenter =
            transform.TransformPoint(controller.center);

        Vector3 bottomSphereCenter =
            worldCenter -
            Vector3.up *
            Mathf.Max(0f, worldHalfHeight - worldRadius);

        float probeRadius = Mathf.Max(
            0.01f,
            worldRadius * 0.85f);

        float lift = Mathf.Max(
            0.05f,
            controller.skinWidth + 0.02f);

        Vector3 origin =
            bottomSphereCenter + Vector3.up * lift;

        float radiusDifference =
            worldRadius - probeRadius;

        float castDistance =
            maximumDistance + lift + radiusDifference;

        int hitCount = Physics.SphereCastNonAlloc(
            origin,
            probeRadius,
            Vector3.down,
            groundHits,
            castDistance,
            groundMask,
            QueryTriggerInteraction.Ignore);

        float minimumNormalY = Mathf.Cos(
            controller.slopeLimit * Mathf.Deg2Rad);

        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = groundHits[i];

            if (IsIgnoredCollider(hit.collider) ||
                hit.collider.GetComponentInParent<PlayerOwnership>() != null)
                continue;

            if (hit.normal.y < minimumNormalY)
                continue;

            float distance = Mathf.Max(
                0f,
                hit.distance - lift - radiusDifference);

            if (distance > maximumDistance)
                continue;

            if (distance < groundDistance)
            {
                groundDistance = distance;
                found = true;
            }
        }

        return found;
    }

    private void BeginPostureTransition(
        PostureState newState)
    {
        CurrentPosture = newState;
        postureElapsed = 0f;
        postureStartAmount = CrouchAmount;
        gamepadSprinting = false;
    }

    private void ApplyPosture(float amount)
    {
        amount = Mathf.Clamp01(amount);

        float newHeight = GetHeightForAmount(amount);

        Vector3 newCenter = standingCenter;

        newCenter.y -=
            (standingHeight - newHeight) * 0.5f;

        if (Mathf.Abs(
            controller.height - newHeight) > 0.0001f)
        {
            controller.height = newHeight;
            controller.center = newCenter;
        }

        CrouchAmount = amount;
    }

    private void UpdatePosture(
        bool recovering,
        bool physicallyGrounded,
        float deltaTime)
    {
        if (recovering || !physicallyGrounded)
            return;

        if (!IsPostureTransitioning &&
            crouchAction.WasPressedThisFrame())
        {
            if (CurrentPosture == PostureState.Standing)
            {
                BeginPostureTransition(
                    PostureState.EnteringCrouch);
            }
            else if (
                CurrentPosture == PostureState.Crouched &&
                CanExpandToHeight(standingHeight))
            {
                BeginPostureTransition(
                    PostureState.ExitingCrouch);
            }
        }

        if (!IsPostureTransitioning)
            return;

        postureElapsed += deltaTime;

        if (CurrentPosture == PostureState.EnteringCrouch)
        {
            float progress = Mathf.Clamp01(
                postureElapsed /
                Mathf.Max(0.01f, enterCrouchDuration));

            float amount = Mathf.Lerp(
                postureStartAmount,
                1f,
                Mathf.SmoothStep(0f, 1f, progress));

            ApplyPosture(amount);

            if (progress >= 1f)
            {
                ApplyPosture(1f);
                CurrentPosture = PostureState.Crouched;
            }
        }
        else if (
            CurrentPosture == PostureState.ExitingCrouch)
        {
            float progress = Mathf.Clamp01(
                postureElapsed /
                Mathf.Max(0.01f, exitCrouchDuration));

            float amount = Mathf.Lerp(
                postureStartAmount,
                0f,
                Mathf.SmoothStep(0f, 1f, progress));

            float desiredHeight =
                GetHeightForAmount(amount);

            if (!CanExpandToHeight(desiredHeight))
            {
                BeginPostureTransition(
                    PostureState.EnteringCrouch);

                return;
            }

            ApplyPosture(amount);

            if (progress >= 1f)
            {
                ApplyPosture(0f);
                CurrentPosture = PostureState.Standing;
            }
        }
    }

    private void Update()
    {
        if (cameraTransform == null ||
            !playerInput.inputIsActive ||
            moveAction == null ||
            !controller.enabled)
        {
            if (combat != null) { combat.CancelTurn(); combat.ReportSprintIntent(false); }
            attackLookTracking = false;
            attackLookVelocity = 0f;
            ResetLocomotionResponse();
            gamepadSprinting = false;
            HorizontalVelocity = Vector3.zero;
            HorizontalSpeed = 0f;
            CombatMovementActive = false;
            return;
        }

        float deltaTime = Time.deltaTime;

        if (deltaTime <= 0f)
            return;

        // NetworkTransform moves remote bodies outside CharacterController.Move.
        // Synchronize their physics poses before local movement and queries.
        Physics.SyncTransforms();

        hardLandingRecoveryRemaining = Mathf.Max(
            0f,
            hardLandingRecoveryRemaining - deltaTime);

        bool recovering = IsRecoveringFromHardLanding;

        bool wasGrounded = groundingInitialized
            ? IsPhysicallyGrounded
            : controller.isGrounded;

        groundingInitialized = true;

        bool combatRequested = combat != null && (combat.InCombat || (combat.WeaponDrawn && IsLockedOn));
        bool combatBusy = combat != null && combat.IsBusy;
        bool weaponDrawn = combat != null && combat.WeaponDrawn;

        UpdatePosture(
            recovering || combatBusy || (weaponDrawn && CurrentPosture == PostureState.Standing),
            wasGrounded,
            deltaTime);

        bool movementLocked =
            recovering || IsPostureTransitioning || (combat != null && combat.MovementCommitted);

        bool fullyStanding =
            CurrentPosture == PostureState.Standing;

        CombatMovementActive = combatRequested && fullyStanding && wasGrounded;

        Vector2 input = Vector2.ClampMagnitude(
            moveAction.ReadValue<Vector2>(), 1f);

        bool usingGamepad =
            playerInput.currentControlScheme == "Gamepad";

        bool walkToggled =
            !movementLocked &&
            fullyStanding &&
            toggleWalkAction.WasPressedThisFrame();

        if (walkToggled)
        {
            walking = !walking;
            gamepadSprinting = false;
        }

        bool sprinting;

        if (usingGamepad)
        {
            if (!movementLocked &&
                fullyStanding &&
                sprintAction.WasPressedThisFrame() &&
                !walkToggled &&
                input.sqrMagnitude > 0.01f)
            {
                gamepadSprinting = !gamepadSprinting;

                if (gamepadSprinting)
                    walking = false;
            }

            if (input.sqrMagnitude <= 0.01f ||
                !fullyStanding)
            {
                gamepadSprinting = false;
            }

            sprinting = gamepadSprinting;
        }
        else
        {
            gamepadSprinting = false;

            sprinting =
                fullyStanding &&
                sprintAction.IsPressed();
        }

        if (CombatMovementActive)
        {
            sprinting = false;
            gamepadSprinting = false;
        }

        if (combat != null)
        {
            if (!combat.CanSprintWithStamina)
                sprinting = false;
            combat.ReportSprintIntent(sprinting && !movementLocked && fullyStanding &&
                wasGrounded && input.sqrMagnitude > 0.01f);
        }

        Vector3 forward = cameraTransform.forward;
        Vector3 right = cameraTransform.right;

        forward.y = 0f;
        right.y = 0f;

        forward.Normalize();
        right.Normalize();

        Vector3 direction = CombatMovementActive
            ? CombatDirection(input, forward)
            : Vector3.ClampMagnitude(forward * input.y + right * input.x, 1f);

        if (movementLocked)
            direction = Vector3.zero;

        float speed = walking ? walkSpeed : runSpeed;

        if (sprinting)
            speed = sprintSpeed;

        if (!fullyStanding)
            speed = crouchSpeed;

        bool useWalkSpeed = walking || (CombatMovementActive && combat != null && combat.GuardMovementActive);
        if (CombatMovementActive)
        {
            speed = useWalkSpeed ? CombatMoveSpeed : CombatJogSpeed;
            speed *= combat != null ? combat.GuardMovementMultiplier : 1f;
        }

        Vector3 lockFacing = combat != null && (combat.WeaponDrawn || combat.AttackTurnSpeed > 0f) ? LockFacingDirection() : Vector3.zero;
        Vector3 facing = lockFacing.sqrMagnitude > 0.001f ? lockFacing :
            (CombatMovementActive ? forward : direction);
        bool lockedFacing = lockFacing.sqrMagnitude > 0.001f;
        Vector3 turnForward = lockedFacing ? lockFacing : forward;

        float attackTurn = combat != null && movementLocked && !recovering &&
            !IsPostureTransitioning && fullyStanding && wasGrounded ? combat.AttackTurnSpeed : 0f;
        bool stationaryIntent = !movementLocked && fullyStanding && wasGrounded &&
            input.sqrMagnitude <= 0.01f && locomotionSpeed <= 0.08f;
        bool authoredTurn = combat != null && combat.UpdateStationaryTurn(turnForward,
            stationaryIntent && HorizontalSpeed <= 0.08f, deltaTime, lockedFacing);
        // After a dodge, the previous frame's displacement may still report
        // motion. Do not slide the idle character around while waiting to turn.
        bool waitingForLockTurn = lockedFacing && stationaryIntent && HorizontalSpeed > 0.08f;
        if (attackTurn > 0f && turnForward.sqrMagnitude > 0.01f)
        {
            if (!attackLookTracking)
            {
                attackLookYaw = transform.eulerAngles.y;
                attackLookVelocity = 0f;
                attackLookTracking = true;
            }
            float desiredYaw = Mathf.Atan2(turnForward.x, turnForward.z) * Mathf.Rad2Deg;
            attackLookYaw = Mathf.SmoothDampAngle(attackLookYaw, desiredYaw,
                ref attackLookVelocity, attackLookSmoothTime, Mathf.Infinity, deltaTime);
            transform.rotation = Quaternion.RotateTowards(transform.rotation,
                Quaternion.Euler(0f, attackLookYaw, 0f), attackTurn * attackTurnMultiplier * deltaTime);
        }
        else if (!authoredTurn && !waitingForLockTurn && !movementLocked && facing.sqrMagnitude > 0.01f)
        {
            Quaternion targetRotation =
                Quaternion.LookRotation(facing);

            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                1f - Mathf.Exp(
                    -rotationSpeed * deltaTime));
        }

        if (attackTurn <= 0f) { attackLookTracking = false; attackLookVelocity = 0f; }

        bool jumpedThisFrame = false;

        if (wasGrounded)
        {
            verticalVelocity = -groundStickVelocity;

            if (!movementLocked &&
                fullyStanding &&
                !CombatMovementActive && !weaponDrawn && !combatBusy &&
                jumpAction.WasPressedThisFrame())
            {
                verticalVelocity = Mathf.Sqrt(
                    jumpHeight * -2f * gravity);

                jumpedThisFrame = true;

                IsMovingJump =
                    direction.sqrMagnitude > 0.01f;

                JumpSequence++;

                trackingAirborne = true;
                confirmedAirborne = true;
                airborneTime = 0f;
                airborneStartHeight = transform.position.y;

                IsGrounded = false;
            }
        }

        // Disable stair assistance during actual airborne motion.
        controller.stepOffset =
            wasGrounded && !jumpedThisFrame
                ? Mathf.Min(
                    standingStepOffset,
                    controller.height)
                : 0f;

        verticalVelocity += gravity * deltaTime;

        float preCollisionVerticalVelocity =
            verticalVelocity;

        Vector3 previousPosition = transform.position;

        Vector3 planarVelocity = direction * speed;
        if (movementLocked)
        {
            ResetLocomotionResponse();
            planarVelocity = Vector3.zero;
        }
        else if (fullyStanding && wasGrounded && !jumpedThisFrame)
        {
            float target = planarVelocity.magnitude;
            if (target > 0.001f)
                locomotionDirection = planarVelocity / target;
            else
                target = 0f;

            if (target <= 0f && locomotionSpeed > 0f)
            {
                if (stopDuration <= 0f)
                {
                    stopStartSpeed = locomotionSpeed;
                    stopElapsed = 0f;
                    stopDuration = Mathf.Max(0.01f, CombatMovementActive ? combatStopTime * (0.14f / 0.22f) :
                        locomotionSpeed > runSpeed + 0.01f ? sprintStopTime :
                        locomotionSpeed > walkSpeed + 0.01f ? jogStopTime : walkStopTime);
                }
                stopElapsed += deltaTime;
                float t = Mathf.Clamp01(stopElapsed / stopDuration);
                locomotionSpeed = Mathf.Lerp(stopStartSpeed, 0f, Mathf.SmoothStep(0f, 1f, t));
                locomotionTarget = 0f;
            }
            else
            {
                stopDuration = 0f;
                if (!Mathf.Approximately(target, locomotionTarget))
                {
                float duration = target < locomotionSpeed ? stoppingTime :
                    sprinting ? sprintAccelerationTime : useWalkSpeed ? walkAccelerationTime : jogAccelerationTime;
                // Use the full gait speed as the acceleration scale, so analog input
                // changes do not continually restart a fixed-duration interpolation.
                float scale = Mathf.Max(speed, locomotionSpeed, locomotionTarget);
                locomotionRate = scale / Mathf.Max(0.01f, duration);
                locomotionTarget = target;
            }
                locomotionSpeed = Mathf.MoveTowards(locomotionSpeed, target, locomotionRate * deltaTime);
            }
            planarVelocity = locomotionDirection * locomotionSpeed;
        }
        else
        {
            // Preserve existing crouch and airborne control; seed the next grounded ramp.
            stopDuration = 0f;
            locomotionSpeed = planarVelocity.magnitude;
            locomotionTarget = locomotionSpeed;
            locomotionRate = Mathf.Max(speed, 0.1f) / Mathf.Max(0.01f, jogAccelerationTime);
            locomotionDirection = planarVelocity.normalized;
        }
        // Blend actual planar velocity, not just the animation. Opposite
        // directions pass through zero instead of instantly reversing.
        if (CombatMovementActive && !movementLocked && !jumpedThisFrame)
        {
            if (!combatDirectionTracking)
            {
                combatVelocityResponse = HorizontalVelocity;
                combatVelocityResponse.y = 0f;
                combatDirectionTracking = true;
            }
            if (direction.sqrMagnitude > 0.0001f)
            {
                combatVelocityResponse = Vector3.Lerp(combatVelocityResponse, planarVelocity,
                    1f - Mathf.Exp(-deltaTime / combatDirectionSmoothTime));
                planarVelocity = combatVelocityResponse;
            }
            else
            {
                // Preserve the existing stopping envelope without redirecting
                // the residual velocity toward the last requested direction.
                planarVelocity = combatVelocityResponse.normalized *
                    Mathf.Min(combatVelocityResponse.magnitude, planarVelocity.magnitude);
                combatVelocityResponse = planarVelocity;
            }
        }
        else
        {
            combatDirectionTracking = false;
            combatVelocityResponse = Vector3.zero;
        }
        Vector3 velocity = planarVelocity;
        velocity.y = verticalVelocity;

        Vector3 attackStep = combat != null && wasGrounded && !recovering
            ? combat.ConsumeAttackDisplacement(deltaTime) : Vector3.zero;
        // NetworkTransform moves remote capsules outside the physics step.
        // Refresh their poses before sweeping local locomotion and combat motion.
        Physics.SyncTransforms();
        // Preserve vertical gravity and grounding; resolve only the planar
        // body trajectory. Hurtbox triggers are not used as physical barriers.
        Vector3 desiredMove = velocity * deltaTime + attackStep;
        if (combat != null && combat.Paired && wasGrounded)
            desiredMove += combat.PairStep(deltaTime);
        CollisionFlags collisions =
            controller.Move(ResolvePlayerBodyMotion(desiredMove, deltaTime));

        if ((collisions & CollisionFlags.Above) != 0 &&
            verticalVelocity > 0f)
        {
            verticalVelocity = 0f;
        }

        bool groundedAfterMove =
            ((collisions & CollisionFlags.Below) != 0 ||
             controller.isGrounded) &&
            verticalVelocity <= 0f &&
            !jumpedThisFrame;

        // Ground snapping is only allowed immediately after
        // supported movement, never during a genuine jump or fall.
        if (!groundedAfterMove &&
            wasGrounded &&
            !jumpedThisFrame &&
            !confirmedAirborne &&
            verticalVelocity <= 0f)
        {
            float snapLimit = Mathf.Min(
                groundSnapDistance,
                standingStepOffset);

            if (snapLimit > 0f &&
                TryGetWalkableGround(
                    snapLimit,
                    out float groundDistance))
            {
                float snapAmount = Mathf.Min(
                    groundDistance + 0.02f,
                    groundSnapSpeed * deltaTime);

                if (snapAmount > 0f)
                {
                    CollisionFlags snapCollisions =
                        controller.Move(
                            Vector3.down * snapAmount);

                    groundedAfterMove =
                        (snapCollisions &
                         CollisionFlags.Below) != 0 ||
                        controller.isGrounded;
                }
            }
        }

        IsPhysicallyGrounded = groundedAfterMove;

        UpdateAirborneState(
            previousPosition.y,
            preCollisionVerticalVelocity,
            jumpedThisFrame,
            deltaTime);

        if (IsPhysicallyGrounded)
        {
            verticalVelocity = -groundStickVelocity;

            controller.stepOffset = Mathf.Min(
                standingStepOffset,
                controller.height);
        }
        else
        {
            controller.stepOffset = 0f;
        }

        Vector3 displacement =
            transform.position - previousPosition;

        displacement.y = 0f;

        HorizontalVelocity = displacement / deltaTime;
        HorizontalSpeed = HorizontalVelocity.magnitude;
    }

    private void UpdateAirborneState(
        float previousHeight,
        float impactVelocity,
        bool jumpedThisFrame,
        float deltaTime)
    {
        if (!IsPhysicallyGrounded)
        {
            if (!trackingAirborne)
            {
                trackingAirborne = true;
                confirmedAirborne = false;
                airborneTime = 0f;
                airborneStartHeight = previousHeight;

                IsMovingJump = false;
            }

            airborneTime += deltaTime;

            float fallDistance = Mathf.Max(
                0f,
                airborneStartHeight - transform.position.y);

            float minimumDrop = Mathf.Max(
                0.01f,
                fallAnimationMinimumDrop);

            bool nearbyGround = TryGetWalkableGround(
                Mathf.Max(0.3f, minimumDrop - fallDistance),
                out _);

            if (!confirmedAirborne &&
                verticalVelocity < 0f &&
                !nearbyGround &&
                (fallDistance >= minimumDrop ||
                 airborneTime >= fallGracePeriod))
            {
                confirmedAirborne = true;
            }

            IsGrounded = !confirmedAirborne;

            return;
        }

        if (trackingAirborne || jumpedThisFrame)
        {
            float impactSpeed = Mathf.Max(
                0f,
                -impactVelocity);

            bool hardImpact =
                impactSpeed >= hardLandingThreshold;

            float totalDrop = Mathf.Max(
                0f,
                airborneStartHeight - transform.position.y);

            bool shortLanding =
                !confirmedAirborne &&
                totalDrop >= shortLandingMinimumDrop;

            if (confirmedAirborne || hardImpact || shortLanding)
            {
                if (!confirmedAirborne)
                    ShortLandingSequence++;

                LandingImpactSpeed = impactSpeed;
                LandingSequence++;

                if (hardImpact)
                {
                    hardLandingRecoveryRemaining =
                        hardLandingRecoveryDuration;
                }
            }

            trackingAirborne = false;
            confirmedAirborne = false;
            airborneTime = 0f;
        }

        IsGrounded = true;
    }
}
