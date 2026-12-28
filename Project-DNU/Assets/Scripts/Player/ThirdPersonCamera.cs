
using UnityEngine;
using UnityEngine.InputSystem;

public class ThirdPersonCamera : MonoBehaviour
{
    [Header("Target")]
    [SerializeField] private Transform target;
    [SerializeField] private float targetHeight = 0.7f;

    [Header("Camera Settings")]
    [SerializeField] private float sensitivity = 0.15f;
    [SerializeField] private float gamepadSensitivity = 180f;
    [SerializeField] private float distance = 4f;

    [Header("Crouch Camera")]
    [SerializeField, Min(0f)]
    private float crouchHeightOffset = 0.4f;

    [SerializeField, Min(0.01f)]
    private float crouchSmoothTime = 0.05f;

    [Header("Vertical Rotation")]
    [SerializeField] private float minPitch = -30f;
    [SerializeField] private float maxPitch = 70f;

    [Header("Camera Collision")]
    [SerializeField] private float collisionRadius = 0.2f;
    [SerializeField] private LayerMask collisionMask;

    private PlayerInput playerInput;
    private PlayerMovement playerMovement;
    private PlayerCombat combat;
    [SerializeField, Range(0.1f, 1f)] private float attackLookMultiplier = 0.5f;
    private float currentLookMultiplier = 1f;
    private InputAction lookAction;

    private float yaw;
    private float pitch = 15f;

    private float currentTargetHeight;
    private float targetHeightVelocity;

    private void Start()
    {
        if (target == null)
        {
            Debug.LogError("Camera target is missing.", this);
            enabled = false;
            return;
        }

        playerInput = target.GetComponent<PlayerInput>();

        if (playerInput == null)
        {
            Debug.LogError("Target has no Player Input.", this);
            enabled = false;
            return;
        }

        playerMovement = target.GetComponent<PlayerMovement>();
        combat = target.GetComponent<PlayerCombat>();

        lookAction = playerInput.actions.FindAction(
            "Gameplay/Look", true);

        yaw = target.eulerAngles.y;

        currentTargetHeight = GetDesiredTargetHeight();
        targetHeightVelocity = 0f;

        UpdateCursorState();
    }

    private void UpdateCursorState()
    {
        if (playerInput.currentControlScheme == "KeyboardMouse")
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    private float GetDesiredTargetHeight()
    {
        float crouchAmount = playerMovement != null
            ? Mathf.Clamp01(playerMovement.CrouchAmount)
            : 0f;

        return targetHeight -
            crouchHeightOffset * crouchAmount;
    }

    private void UpdateCameraHeight()
    {
        float desiredHeight = GetDesiredTargetHeight();

        currentTargetHeight = Mathf.SmoothDamp(
            currentTargetHeight,
            desiredHeight,
            ref targetHeightVelocity,
            Mathf.Max(0.01f, crouchSmoothTime),
            Mathf.Infinity,
            Time.deltaTime);
    }

    private void LateUpdate()
    {
        if (target == null ||
            playerInput == null ||
            !playerInput.inputIsActive ||
            lookAction == null)
        {
            return;
        }

        Vector2 lookInput =
            lookAction.ReadValue<Vector2>();

        bool usingGamepad =
            playerInput.currentControlScheme == "Gamepad";

        float lookMultiplier = usingGamepad
            ? gamepadSensitivity * Time.deltaTime
            : sensitivity;

        float desiredLookMultiplier = combat != null && combat.AttackTurnSpeed > 0f ? attackLookMultiplier : 1f;
        currentLookMultiplier = Mathf.Lerp(currentLookMultiplier, desiredLookMultiplier,
            1f - Mathf.Exp(-Time.deltaTime / 0.08f));
        lookMultiplier *= currentLookMultiplier;

        if (usingGamepad ||
            Cursor.lockState == CursorLockMode.Locked)
        {
            yaw += lookInput.x * lookMultiplier;
            pitch -= lookInput.y * lookMultiplier;
        }

        pitch = Mathf.Clamp(
            pitch,
            minPitch,
            maxPitch);

        Quaternion rotation =
            Quaternion.Euler(pitch, yaw, 0f);

        // Follow the coordinated physical posture.
        UpdateCameraHeight();

        Vector3 pivot =
            target.position +
            Vector3.up * currentTargetHeight;

        Vector3 direction =
            rotation * Vector3.back;

        float actualDistance = distance;

        if (Physics.SphereCast(
            pivot,
            collisionRadius,
            direction,
            out RaycastHit hit,
            distance,
            collisionMask,
            QueryTriggerInteraction.Ignore))
        {
            actualDistance = Mathf.Max(
                0.1f,
                hit.distance - 0.05f);
        }

        transform.position =
            pivot + direction * actualDistance;

        float impulse = combat != null ? combat.CameraImpact : 0f;
        // Rotation-only impulse preserves camera collision clearance and never feeds back into aim.
        transform.rotation = rotation * Quaternion.Euler(-1.4f * impulse, 0.65f * impulse * Mathf.Sin(Time.unscaledTime * 70f), 0f);
    }
}
