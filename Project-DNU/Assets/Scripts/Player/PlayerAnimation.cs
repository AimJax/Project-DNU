
using UnityEngine;
using Unity.Netcode;

[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerMovement))]
public class PlayerAnimation : NetworkBehaviour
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

    [Header("Airborne Settings")]
    [SerializeField] private float hardLandingThreshold = 10f;

    private static readonly int SpeedHash =
        Animator.StringToHash("Speed");

    private static readonly int GroundedHash =
        Animator.StringToHash("Grounded");

    private static readonly int VerticalVelocityHash =
        Animator.StringToHash("VerticalVelocity");

    private static readonly int JumpHash =
        Animator.StringToHash("Jump");

    private static readonly int MovingJumpHash =
        Animator.StringToHash("MovingJump");

    private static readonly int HardLandingHash =
        Animator.StringToHash("HardLanding");

    private PlayerMovement movement;
    private Vector3 previousPosition;

    private uint lastJumpSequence;
    private uint lastLandingSequence;

    private bool hardLanding;

    // Owner-authoritative animation telemetry
    private NetworkVariable<bool> networkGrounded =
        new NetworkVariable<bool>(
            true,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> networkVerticalVelocity =
        new NetworkVariable<float>(
            0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private NetworkVariable<bool> networkMovingJump =
        new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private NetworkVariable<bool> networkHardLanding =
        new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private NetworkVariable<uint> networkJumpSequence =
        new NetworkVariable<uint>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private void Awake()
    {
        movement = GetComponent<PlayerMovement>();

        if (animator == null)
        {
            animator = GetComponentInChildren<Animator>(true);
        }
    }

    private void OnEnable()
    {
        previousPosition = transform.position;
    }

    public override void OnNetworkSpawn()
    {
        previousPosition = transform.position;

        lastJumpSequence = IsOwner
            ? movement.JumpSequence
            : networkJumpSequence.Value;

        lastLandingSequence = movement.LandingSequence;
    }

    private void LateUpdate()
    {
        Vector3 currentPosition = transform.position;
        Vector3 displacement =
            currentPosition - previousPosition;

        previousPosition = currentPosition;

        if (animator == null || Time.deltaTime <= 0f)
            return;

        // Preserve existing locomotion calculation.
        displacement.y = 0f;

        float horizontalSpeed =
            displacement.magnitude / Time.deltaTime;

        float animationSpeed =
            CalculateAnimationSpeed(horizontalSpeed);

        animator.SetFloat(
            SpeedHash,
            animationSpeed,
            dampingTime,
            Time.deltaTime);

        // Offline players and online owners use
        // their actual movement telemetry.
        if (!IsSpawned || IsOwner)
        {
            if (movement == null || !movement.isActiveAndEnabled)
                return;

            UpdateLocalAirborneAnimation();
        }
        else
        {
            UpdateRemoteAirborneAnimation();
        }
    }

    private void UpdateLocalAirborneAnimation()
    {
        bool grounded = movement.IsGrounded;
        float verticalVelocity = movement.VerticalVelocity;
        bool movingJump = movement.IsMovingJump;

        bool jumped =
            movement.JumpSequence != lastJumpSequence;

        bool landed =
            movement.LandingSequence != lastLandingSequence;

        if (jumped)
        {
            lastJumpSequence = movement.JumpSequence;
            hardLanding = false;
        }

        if (!grounded)
        {
            hardLanding = false;
        }

        if (landed)
        {
            lastLandingSequence = movement.LandingSequence;

            hardLanding =
                movement.LandingImpactSpeed >=
                hardLandingThreshold;
        }

        ApplyAirborneParameters(
            grounded,
            verticalVelocity,
            movingJump,
            hardLanding,
            jumped);

        // Never write network variables in offline mode.
        if (IsSpawned && IsOwner)
        {
            networkGrounded.Value = grounded;
            networkVerticalVelocity.Value = verticalVelocity;
            networkMovingJump.Value = movingJump;
            networkHardLanding.Value = hardLanding;
            networkJumpSequence.Value = movement.JumpSequence;
        }
    }

    private void UpdateRemoteAirborneAnimation()
    {
        bool jumped =
            networkJumpSequence.Value != lastJumpSequence;

        if (jumped)
        {
            lastJumpSequence = networkJumpSequence.Value;
        }

        ApplyAirborneParameters(
            networkGrounded.Value,
            networkVerticalVelocity.Value,
            networkMovingJump.Value,
            networkHardLanding.Value,
            jumped);
    }

    private void ApplyAirborneParameters(
        bool grounded,
        float verticalVelocity,
        bool movingJump,
        bool isHardLanding,
        bool jumped)
    {
        animator.SetBool(GroundedHash, grounded);

        animator.SetFloat(
            VerticalVelocityHash,
            verticalVelocity);

        animator.SetBool(MovingJumpHash, movingJump);

        animator.SetBool(
            HardLandingHash,
            isHardLanding);

        if (jumped)
        {
            animator.ResetTrigger(JumpHash);
            animator.SetTrigger(JumpHash);
        }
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
