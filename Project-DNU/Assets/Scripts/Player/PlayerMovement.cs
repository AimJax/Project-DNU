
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

    [Header("Movement")]
    [SerializeField] private float walkSpeed = 2f;
    [SerializeField] private float runSpeed = 4.5f;
    [SerializeField] private float sprintSpeed = 7f;
    [SerializeField] private float rotationSpeed = 12f;

    [Header("Crouch")]
    [SerializeField] private float crouchSpeed = 1.5f;
    [SerializeField] private float crouchHeight = 1.2f;
    [SerializeField] private float enterCrouchDuration = 0.65f;
    [SerializeField] private float exitCrouchDuration = 0.60f;
    [SerializeField] private LayerMask obstructionMask = ~0;

    [Header("Jump and Gravity")]
    [SerializeField] private float jumpHeight = 1.2f;
    [SerializeField] private float gravity = -20f;

    [Header("Fall Detection")]
    [SerializeField, Min(0f)]
    private float fallGracePeriod = 0.25f;

    [SerializeField, Min(0f)]
    private float minimumFallDistance = 0.6f;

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
    private float airborneTime;
    private float airborneStartHeight;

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

    public bool IsRecoveringFromHardLanding =>
        hardLandingRecoveryRemaining > 0f;

    public float HardLandingRecoveryRemaining =>
        hardLandingRecoveryRemaining;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        playerInput = GetComponent<PlayerInput>();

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
    }

    private void OnDisable()
    {
        gamepadSprinting = false;
        hardLandingRecoveryRemaining = 0f;

        trackingAirborne = false;
        confirmedAirborne = false;
        airborneTime = 0f;

        IsGrounded = true;
        IsPhysicallyGrounded = false;

        CurrentPosture = PostureState.Standing;
        CrouchAmount = 0f;
        postureElapsed = 0f;
        HorizontalSpeed = 0f;
        verticalVelocity = 0f;

        if (controller != null)
        {
            controller.height = standingHeight;
            controller.center = standingCenter;
            controller.stepOffset = standingStepOffset;
        }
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
            if (hit == null || hit == controller)
                continue;

            if (hit.transform == transform ||
                hit.transform.IsChildOf(transform))
                continue;

            if (Physics.GetIgnoreLayerCollision(
                gameObject.layer,
                hit.gameObject.layer))
                continue;

            if (Physics.GetIgnoreCollision(controller, hit))
                continue;

            return false;
        }

        return true;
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

        // Preserve the original bottom of the capsule.
        newCenter.y -=
            (standingHeight - newHeight) * 0.5f;

        // Preserve the established stair-climbing settings.
        controller.stepOffset = Mathf.Min(
            standingStepOffset,
            newHeight);

        if (Mathf.Abs(controller.height - newHeight) > 0.0001f)
        {
            controller.height = newHeight;
            controller.center = newCenter;
        }

        CrouchAmount = amount;
    }

    private void UpdatePosture(
        bool recovering,
        float deltaTime)
    {
        bool physicallyGrounded = controller.isGrounded;

        // Accept toggles only from stable posture states.
        if (!recovering &&
            physicallyGrounded &&
            !IsPostureTransitioning &&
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

        // Pause posture progression during hard landing recovery.
        if (recovering)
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

            // Recheck clearance throughout expansion.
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
            moveAction == null)
        {
            gamepadSprinting = false;
            return;
        }

        float deltaTime = Time.deltaTime;

        hardLandingRecoveryRemaining = Mathf.Max(
            0f,
            hardLandingRecoveryRemaining - deltaTime);

        bool recovering = IsRecoveringFromHardLanding;

        // Capture grounding before changing capsule dimensions.
        bool wasGrounded = controller.isGrounded;

        UpdatePosture(recovering, deltaTime);

        bool movementLocked =
            recovering || IsPostureTransitioning;

        bool fullyStanding =
            CurrentPosture == PostureState.Standing;

        Vector2 input = moveAction.ReadValue<Vector2>();

        input = Vector2.ClampMagnitude(input, 1f);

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

        Vector3 forward = cameraTransform.forward;
        Vector3 right = cameraTransform.right;

        forward.y = 0f;
        right.y = 0f;

        forward.Normalize();
        right.Normalize();

        Vector3 direction =
            forward * input.y + right * input.x;

        if (movementLocked)
            direction = Vector3.zero;

        float speed = walking ? walkSpeed : runSpeed;

        if (sprinting)
            speed = sprintSpeed;

        if (!fullyStanding)
            speed = crouchSpeed;

        if (!movementLocked &&
            direction.sqrMagnitude > 0.01f)
        {
            Quaternion targetRotation =
                Quaternion.LookRotation(direction);

            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                targetRotation,
                1f - Mathf.Exp(
                    -rotationSpeed * deltaTime));
        }

        bool jumpedThisFrame = false;

        if (wasGrounded)
        {
            if (verticalVelocity < 0f)
                verticalVelocity = -2f;

            if (!movementLocked &&
                fullyStanding &&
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

        verticalVelocity += gravity * deltaTime;

        float preCollisionVerticalVelocity =
            verticalVelocity;

        Vector3 previousPosition = transform.position;

        Vector3 velocity = direction * speed;
        velocity.y = verticalVelocity;

        CollisionFlags collisions =
            controller.Move(velocity * deltaTime);

        if ((collisions & CollisionFlags.Above) != 0 &&
            verticalVelocity > 0f)
        {
            verticalVelocity = 0f;
        }

        IsPhysicallyGrounded =
            controller.isGrounded &&
            verticalVelocity <= 0f;

        UpdateAirborneState(
            previousPosition.y,
            preCollisionVerticalVelocity,
            jumpedThisFrame,
            deltaTime);

        Vector3 displacement =
            transform.position - previousPosition;

        displacement.y = 0f;

        HorizontalSpeed = deltaTime > 0f
            ? displacement.magnitude / deltaTime
            : 0f;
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
            }

            airborneTime += deltaTime;

            float fallDistance = Mathf.Max(
                0f,
                airborneStartHeight - transform.position.y);

            if (!confirmedAirborne &&
                airborneTime >= fallGracePeriod &&
                fallDistance >= minimumFallDistance &&
                verticalVelocity < 0f)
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

            if (confirmedAirborne || hardImpact)
            {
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
