using UnityEngine;

[DisallowMultipleComponent]
public class PlayerAnimation : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Animator animator;

    [Header("Movement Speeds")]
    [SerializeField] private float walkSpeed = 2f;
    [SerializeField] private float jogSpeed = 4.5f;
    [SerializeField] private float sprintSpeed = 7f;

    [Header("Animation Settings")]
    [SerializeField] private float dampingTime = 0.12f;
    [SerializeField] private float idleThreshold = 0.08f;

    private static readonly int SpeedHash =
        Animator.StringToHash("Speed");

    private Vector3 previousPosition;

    private void Awake()
    {
        if (animator == null)
        {
            animator = GetComponentInChildren<Animator>(true);
        }
    }

    private void OnEnable()
    {
        previousPosition = transform.position;
    }

    private void LateUpdate()
    {
        Vector3 currentPosition = transform.position;
        Vector3 displacement = currentPosition - previousPosition;

        previousPosition = currentPosition;

        if (animator == null || Time.deltaTime <= 0f)
            return;

        displacement.y = 0f;

        float horizontalSpeed =
            displacement.magnitude / Time.deltaTime;

        float animationSpeed =
            CalculateAnimationSpeed(horizontalSpeed);

        animator.SetFloat(
            SpeedHash,
            animationSpeed,
            dampingTime,
            Time.deltaTime
        );
    }

    private float CalculateAnimationSpeed(float speed)
    {
        if (speed <= idleThreshold)
            return 0f;

        if (speed <= walkSpeed)
        {
            return Mathf.InverseLerp(
                0f, walkSpeed, speed);
        }

        if (speed <= jogSpeed)
        {
            return 1f + Mathf.InverseLerp(
                walkSpeed, jogSpeed, speed);
        }

        return 2f + Mathf.InverseLerp(
            jogSpeed, sprintSpeed, speed);
    }
}