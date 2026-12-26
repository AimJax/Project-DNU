using UnityEngine;
using UnityEngine.InputSystem;

public class ThirdPersonCamera : MonoBehaviour
{
    [Header("Target")]
    [SerializeField] private Transform target;
    [SerializeField] private float targetHeight = 0.7f;

    [Header("Camera Settings")]
    [SerializeField] private float sensitivity = 0.15f;
    [SerializeField] private float distance = 4f;
    [SerializeField] private float minDistance = 2f;
    [SerializeField] private float maxDistance = 7f;
    [SerializeField] private float zoomSpeed = 0.5f;

    [Header("Vertical Rotation")]
    [SerializeField] private float minPitch = -30f;
    [SerializeField] private float maxPitch = 70f;

    [Header("Camera Collision")]
    [SerializeField] private float collisionRadius = 0.2f;
    [SerializeField] private LayerMask collisionMask;

    private float yaw;
    private float pitch = 15f;

    private void Start()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;

        if (target != null)
            yaw = target.eulerAngles.y;
    }

    private void LateUpdate()
    {
        if (target == null)
            return;

        Mouse mouse = Mouse.current;
        Keyboard keyboard = Keyboard.current;

        if (mouse == null)
            return;

        // Release cursor with Escape
        if (keyboard != null &&
            keyboard.escapeKey.wasPressedThisFrame)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        // Lock cursor again with left click
        if (mouse.leftButton.wasPressedThisFrame)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        if (Cursor.lockState == CursorLockMode.Locked)
        {
            Vector2 mouseDelta = mouse.delta.ReadValue();

            yaw += mouseDelta.x * sensitivity;
            pitch -= mouseDelta.y * sensitivity;

            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);

            // Mouse wheel zoom
            float scroll = mouse.scroll.ReadValue().y;

            distance -= scroll / 120f * zoomSpeed;
            distance = Mathf.Clamp(
                distance, minDistance, maxDistance
            );
        }

        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);

        Vector3 pivot =
            target.position + Vector3.up * targetHeight;

        Vector3 direction = rotation * Vector3.back;

        float actualDistance = distance;

        // Prevent camera clipping through walls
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
                0.1f, hit.distance - 0.05f
            );
        }

        transform.position =
            pivot + direction * actualDistance;

        transform.rotation = rotation;
    }
}