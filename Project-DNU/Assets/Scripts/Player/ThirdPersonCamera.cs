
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

    [Header("Vertical Rotation")]
    [SerializeField] private float minPitch = -30f;
    [SerializeField] private float maxPitch = 70f;

    [Header("Camera Collision")]
    [SerializeField] private float collisionRadius = 0.2f;
    [SerializeField] private LayerMask collisionMask;

    private PlayerInput playerInput;
    private InputAction lookAction;

    private float yaw;
    private float pitch = 15f;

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

        lookAction = playerInput.actions.FindAction(
            "Gameplay/Look", true);

        yaw = target.eulerAngles.y;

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

    private void LateUpdate()
    {
        if (target == null || playerInput == null ||
            !playerInput.inputIsActive || lookAction == null)
            return;

        Vector2 lookInput = lookAction.ReadValue<Vector2>();

        bool usingGamepad =
            playerInput.currentControlScheme == "Gamepad";

        float lookMultiplier = usingGamepad
            ? gamepadSensitivity * Time.deltaTime
            : sensitivity;

        // Rotate camera
        if (usingGamepad ||
            Cursor.lockState == CursorLockMode.Locked)
        {
            yaw += lookInput.x * lookMultiplier;
            pitch -= lookInput.y * lookMultiplier;
        }

        pitch = Mathf.Clamp(pitch, minPitch, maxPitch);

        Quaternion rotation =
            Quaternion.Euler(pitch, yaw, 0f);

        Vector3 pivot =
            target.position + Vector3.up * targetHeight;

        Vector3 direction = rotation * Vector3.back;

        float actualDistance = distance;

        // Prevent camera clipping through obstacles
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
                0.1f, hit.distance - 0.05f);
        }

        transform.position =
            pivot + direction * actualDistance;

        transform.rotation = rotation;
    }
}
