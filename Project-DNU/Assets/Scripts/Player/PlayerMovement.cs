
using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(PlayerInput))]
public class PlayerMovement : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Transform cameraTransform;

    [Header("Movement")]
    [SerializeField] private float walkSpeed = 2f;
    [SerializeField] private float runSpeed = 4.5f;
    [SerializeField] private float sprintSpeed = 7f;
    [SerializeField] private float rotationSpeed = 12f;

    [Header("Jump and Gravity")]
    [SerializeField] private float jumpHeight = 1.2f;
    [SerializeField] private float gravity = -20f;

    [Header("Fall Detection")]
    [SerializeField, Min(0f)]
    private float fallGracePeriod = 0.15f;

    [SerializeField, Min(0f)]
    private float minimumFallDistance = 0.25f;

    [Header("Hard Landing Recovery")]
    [SerializeField] private float hardLandingThreshold = 10f;
    [SerializeField] private float hardLandingRecoveryDuration = 1.1f;

    private CharacterController controller;
    private PlayerInput playerInput;

    private InputAction moveAction;
    private InputAction jumpAction;
    private InputAction sprintAction;
    private InputAction toggleWalkAction;

    private float verticalVelocity;
    private bool walking;
    private bool gamepadSprinting;

    private float hardLandingRecoveryRemaining;

    // Airborne classification.
    private bool trackingAirborne;
    private bool confirmedAirborne;
    private float airborneTime;
    private float airborneStartHeight;

    // Physical grounding is separate from animation grounding.
    public bool IsPhysicallyGrounded { get; private set; }

    // Filtered animation telemetry.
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

        // Update hard landing recovery.
        hardLandingRecoveryRemaining = Mathf.Max(
            0f,
            hardLandingRecoveryRemaining - deltaTime);

        bool recovering = IsRecoveringFromHardLanding;

        Vector2 input = moveAction.ReadValue<Vector2>();
        input = Vector2.ClampMagnitude(input, 1f);

        bool usingGamepad =
            playerInput.currentControlScheme == "Gamepad";

        // Toggle walking.
        bool walkToggled =
            !recovering &&
            toggleWalkAction.WasPressedThisFrame();

        if (walkToggled)
        {
            walking = !walking;
            gamepadSprinting = false;
        }

        // Device-specific sprint behaviour.
        bool sprinting;

        if (usingGamepad)
        {
            if (!recovering &&
                sprintAction.WasPressedThisFrame() &&
                !walkToggled &&
                input.sqrMagnitude > 0.01f)
            {
                gamepadSprinting = !gamepadSprinting;

                if (gamepadSprinting)
                {
                    walking = false;
                }
            }

            if (input.sqrMagnitude <= 0.01f)
            {
                gamepadSprinting = false;
            }

            sprinting = gamepadSprinting;
        }
        else
        {
            gamepadSprinting = false;
            sprinting = sprintAction.IsPressed();
        }

        // Camera-relative movement.
        Vector3 forward = cameraTransform.forward;
        Vector3 right = cameraTransform.right;

        forward.y = 0f;
        right.y = 0f;

        forward.Normalize();
        right.Normalize();

        Vector3 direction =
            forward * input.y + right * input.x;

        // Prevent horizontal movement during recovery.
        if (recovering)
        {
            direction = Vector3.zero;
        }

        // Select movement speed.
        float speed = walking ? walkSpeed : runSpeed;

        if (sprinting)
        {
            speed = sprintSpeed;
        }

        // Rotate towards movement direction.
        if (!recovering &&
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

        // Use RAW physical grounding for jumping.
        bool wasGrounded = controller.isGrounded;
        bool jumpedThisFrame = false;

        if (wasGrounded)
        {
            if (verticalVelocity < 0f)
            {
                verticalVelocity = -2f;
            }

            if (!recovering &&
                jumpAction.WasPressedThisFrame())
            {
                verticalVelocity =
                    Mathf.Sqrt(jumpHeight * -2f * gravity);

                jumpedThisFrame = true;

                IsMovingJump =
                    direction.sqrMagnitude > 0.01f;

                JumpSequence++;

                // Intentional jumps bypass fall filtering.
                trackingAirborne = true;
                confirmedAirborne = true;
                airborneTime = 0f;
                airborneStartHeight = transform.position.y;

                IsGrounded = false;
            }
        }

        // Preserve existing gravity.
        verticalVelocity += gravity * deltaTime;

        float preCollisionVerticalVelocity =
            verticalVelocity;

        Vector3 previousPosition = transform.position;

        // Preserve existing Character Controller movement.
        Vector3 velocity = direction * speed;
        velocity.y = verticalVelocity;

        CollisionFlags collisions =
            controller.Move(velocity * deltaTime);

        // Prevent upward movement through ceilings.
        if ((collisions & CollisionFlags.Above) != 0 &&
            verticalVelocity > 0f)
        {
            verticalVelocity = 0f;
        }

        // Raw physical grounding after movement.
        IsPhysicallyGrounded =
            controller.isGrounded &&
            verticalVelocity <= 0f;

        // Classify genuine falls and minor interruptions.
        UpdateAirborneState(
            previousPosition.y,
            preCollisionVerticalVelocity,
            jumpedThisFrame,
            deltaTime);

        // Measure actual horizontal movement.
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
            // Start tracking a potential fall.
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

            // Ordinary falls require both sufficient time
            // and sufficient downward displacement.
            if (!confirmedAirborne &&
                airborneTime >= fallGracePeriod &&
                fallDistance >= minimumFallDistance &&
                verticalVelocity < 0f)
            {
                confirmedAirborne = true;
            }

            // Keep locomotion active during minor interruptions.
            IsGrounded = !confirmedAirborne;

            return;
        }

        // Physical ground contact has been restored.
        if (trackingAirborne || jumpedThisFrame)
        {
            float impactSpeed = Mathf.Max(
                0f,
                -impactVelocity);

            bool hardImpact =
                impactSpeed >= hardLandingThreshold;

            // Only genuine airborne events produce landings.
            // Hard impacts are never discarded by filtering.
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

            // Reset airborne classification.
            trackingAirborne = false;
            confirmedAirborne = false;
            airborneTime = 0f;
        }

        IsGrounded = true;
    }
}
