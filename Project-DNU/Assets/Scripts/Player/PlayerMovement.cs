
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

    // Animation telemetry
    public bool IsGrounded { get; private set; }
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

        if (cameraTransform == null && playerInput.camera != null)
        {
            cameraTransform = playerInput.camera.transform;
        }
    }

    private void OnDisable()
    {
        gamepadSprinting = false;
        hardLandingRecoveryRemaining = 0f;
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

        // Update hard landing recovery.
        hardLandingRecoveryRemaining = Mathf.Max(
            0f,
            hardLandingRecoveryRemaining - Time.deltaTime);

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

        // Device-specific sprint behavior.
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

        // Prevent horizontal movement during hard landing.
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
                    -rotationSpeed * Time.deltaTime)
            );
        }

        // Ground detection and jumping.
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
            }
        }

        // Gravity remains active during recovery.
        verticalVelocity += gravity * Time.deltaTime;

        float preCollisionVerticalVelocity =
            verticalVelocity;

        Vector3 previousPosition = transform.position;

        // Move the character.
        Vector3 velocity = direction * speed;
        velocity.y = verticalVelocity;

        CollisionFlags collisions =
            controller.Move(velocity * Time.deltaTime);

        // Prevent upward movement through ceilings.
        if ((collisions & CollisionFlags.Above) != 0
            && verticalVelocity > 0f)
        {
            verticalVelocity = 0f;
        }

        // Update grounded status after movement.
        IsGrounded = controller.isGrounded &&
                     verticalVelocity <= 0f;

        // Record landing impact.
        if ((!wasGrounded || jumpedThisFrame) &&
            IsGrounded)
        {
            LandingImpactSpeed = Mathf.Max(
                0f, -preCollisionVerticalVelocity);

            LandingSequence++;

            // Begin recovery immediately after a hard impact.
            if (LandingImpactSpeed >= hardLandingThreshold)
            {
                hardLandingRecoveryRemaining =
                    hardLandingRecoveryDuration;
            }
        }

        // Measure actual horizontal movement.
        Vector3 displacement =
            transform.position - previousPosition;

        displacement.y = 0f;

        HorizontalSpeed = Time.deltaTime > 0f
            ? displacement.magnitude / Time.deltaTime
            : 0f;
    }
}
