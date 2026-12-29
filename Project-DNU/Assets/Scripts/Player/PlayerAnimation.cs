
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
    [SerializeField] private float crouchSpeed = 1.5f;

    [Header("Remote Crouch Collider")]
    [SerializeField] private float crouchHeight = 1.2f;

    [Header("Animation Settings")]
    [SerializeField] private float dampingTime = 0.12f;
    [SerializeField, Min(0f)] private float groundedLocomotionDamping = 0.05f;
    [SerializeField, Min(0f)] private float groundedStoppingDamping = 0.09f;
    [SerializeField] private float idleThreshold = 0.08f;

    [Header("Crouch Animation Settings")]
    [SerializeField] private float crouchDampingTime = 0.08f;
    [SerializeField] private float remotePostureSmoothTime = 0.08f;

    [Header("Airborne Settings")]
    [SerializeField] private float hardLandingThreshold = 10f;

    private static readonly int SpeedHash =
        Animator.StringToHash("Speed");

    private static readonly int CrouchSpeedHash =
        Animator.StringToHash("CrouchSpeed");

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

    private static readonly int IsCrouchingHash =
        Animator.StringToHash("IsCrouching");

    private static readonly int ShortLandingHash =
        Animator.StringToHash("ShortLanding");

    private Vector2 combatVelocity;
    private static readonly int CombatGaitHash = Animator.StringToHash("CombatGait");
    private static readonly int CombatCadenceHash = Animator.StringToHash("CombatCadence");
    private static readonly int CombatMoveXHash = Animator.StringToHash("CombatMoveX");
    private static readonly int CombatMoveYHash = Animator.StringToHash("CombatMoveY");
    private static readonly int InCombatHash = Animator.StringToHash("InCombat");

    private NetworkVariable<Vector2> networkCombatMove = new NetworkVariable<Vector2>(
        Vector2.zero, NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);
    private PlayerCombat combat;
    private readonly NetworkVariable<bool> networkLockOn = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // The owner reads its own camera; observers use the existing replicated
    // lock-on flag. A stowed weapon must never force combat locomotion.
    public bool LockedCombatStance => combat != null && combat.WeaponDrawn &&
        (IsSpawned && !IsOwner ? networkLockOn.Value : movement != null && movement.IsLockedOn);

    public bool CanShowFatigue => IsSpawned && !IsOwner
        ? CanStartRemoteCombat && networkHorizontalSpeed.Value < .06f
        : movement != null && movement.IsPhysicallyGrounded && movement.HorizontalSpeed < .06f &&
          movement.CurrentPosture == PlayerMovement.PostureState.Standing && !movement.IsRecoveringFromHardLanding;

    public bool CanStartRemoteCombat => networkGrounded.Value &&
        networkPosture.Value == (byte)PlayerMovement.PostureState.Standing &&
        !networkHardLanding.Value;

    private PlayerMovement movement;
    private CharacterController remoteController;

    private float standingHeight;
    private Vector3 standingCenter;
    private float standingStepOffset;

    private float remoteCrouchAmount;
    private float remotePostureVelocity;

    private uint lastJumpSequence;
    private uint lastLandingSequence;
    private uint lastShortLandingSequence;

    private bool hardLanding;

    private NetworkVariable<uint> networkShortLandingSequence =
        new NetworkVariable<uint>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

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

    private NetworkVariable<byte> networkPosture =
        new NetworkVariable<byte>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> networkCrouchAmount =
        new NetworkVariable<float>(
            0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private NetworkVariable<float> networkHorizontalSpeed =
        new NetworkVariable<float>(
            0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner);

    private void Awake()
    {
        movement = GetComponent<PlayerMovement>();
        combat = GetComponent<PlayerCombat>();

        // Movement owns the tuning; legacy serialized fields remain
        // for compatibility with existing prefab data.
        walkSpeed = movement.WalkSpeed;
        jogSpeed = movement.JogSpeed;
        sprintSpeed = movement.SprintSpeed;
        crouchSpeed = movement.CrouchSpeed;
        crouchHeight = movement.CrouchHeight;
        hardLandingThreshold = movement.HardLandingThreshold;

        remoteController =
            GetComponent<CharacterController>();

        if (remoteController != null)
        {
            standingHeight = remoteController.height;
            standingCenter = remoteController.center;
            standingStepOffset = remoteController.stepOffset;
        }

        if (animator == null)
        {
            animator = GetComponentInChildren<Animator>(true);
        }
    }

    private void OnEnable()
    {
        remotePostureVelocity = 0f;
    }

    public override void OnNetworkSpawn()
    {
        lastJumpSequence = IsOwner
            ? movement.JumpSequence
            : networkJumpSequence.Value;

        lastLandingSequence = movement.LandingSequence;

        lastShortLandingSequence = IsOwner
            ? movement.ShortLandingSequence
            : networkShortLandingSequence.Value;

        remoteCrouchAmount = networkCrouchAmount.Value;
        remotePostureVelocity = 0f;

        if (!IsOwner)
        {
            ApplyRemoteCollider(remoteCrouchAmount);
        }
    }

    private void Update()
    {
        if (animator == null ||
            movement == null ||
            Time.deltaTime <= 0f)
        {
            return;
        }

        bool localPlayer = !IsSpawned || IsOwner;

        if (localPlayer && !movement.isActiveAndEnabled)
            return;

        PlayerMovement.PostureState posture =
            localPlayer
                ? movement.CurrentPosture
                : (PlayerMovement.PostureState)
                    networkPosture.Value;

        float horizontalSpeed =
            localPlayer
                ? movement.HorizontalSpeed
                : networkHorizontalSpeed.Value;

        bool grounded =
            localPlayer
                ? movement.IsGrounded
                : networkGrounded.Value;

        bool crouchRequested =
            posture ==
                PlayerMovement.PostureState.EnteringCrouch ||
            posture ==
                PlayerMovement.PostureState.Crouched;

        UpdateLocomotionParameters(
            posture,
            horizontalSpeed,
            grounded);

        UpdateCombatMovement(localPlayer, grounded);

        animator.SetBool(
            IsCrouchingHash,
            crouchRequested && grounded);

        if (localPlayer)
        {
            UpdateLocalAirborneAnimation();

            if (IsSpawned && IsOwner)
            {
                networkPosture.Value = (byte)posture;

                networkCrouchAmount.Value =
                    movement.CrouchAmount;

                networkHorizontalSpeed.Value =
                    horizontalSpeed;
            }
        }
        else
        {
            UpdateRemoteAirborneAnimation();
            UpdateRemoteCrouchCollider();
        }
    }

    private void UpdateCombatMovement(bool localPlayer, bool grounded)
    {
        bool locked = LockedCombatStance;
        if (localPlayer && IsSpawned && IsOwner && networkLockOn.Value != locked)
            networkLockOn.Value = locked;
        // Send achieved velocity in character space, including strafing while locked on.
        Vector2 velocity = Vector2.zero;
        if (localPlayer)
        {
            if (movement.CombatMovementActive && grounded && movement.HorizontalSpeed > idleThreshold)
            {
                Vector3 local = transform.InverseTransformDirection(movement.HorizontalVelocity);
                velocity = new Vector2(local.x, local.z);
            }
            if (IsSpawned && IsOwner)
                networkCombatMove.Value = velocity;
        }
        else if (grounded)
            velocity = networkCombatMove.Value;

        animator.SetBool(InCombatHash, (combat != null && combat.InCombat) || locked);
        float response = localPlayer ? 0.035f : 0.07f;
        combatVelocity = Vector2.Lerp(combatVelocity, velocity, 1f - Mathf.Exp(-Time.deltaTime / response));
        float speed = combatVelocity.magnitude;
        if (speed < 0.01f)
        {
            animator.SetFloat(CombatGaitHash, 0f);
            animator.SetFloat(CombatCadenceHash, 1f);
            return;
        }

        Vector2 direction = combatVelocity / speed;
        float walkSpeedLimit = movement.CombatMoveSpeed;
        float walk = Mathf.Clamp01(speed / walkSpeedLimit);
        float jog = Mathf.InverseLerp(walkSpeedLimit, movement.CombatJogSpeed, speed);

        // Project the adjacent clips' planted travel onto the direction of motion.
        // The walk tree has four spokes and the jog tree has eight.
        float x = Mathf.Abs(direction.x);
        float y = Mathf.Abs(direction.y);
        float walkStride = (0.8f * x * x + 1.04f * y * y) / (x + y);
        float diagonal = Mathf.Min(x, y) * Mathf.Sqrt(2f);
        float cardinal = Mathf.Abs(x - y);
        float straightStride = direction.y < 0f ? 3.06f : 3.6f;
        // Shuffle and diagonal contacts cover 3 metres per full cycle.
        float jogStride = (cardinal * Mathf.Max(x, y) * (x > y ? 3f : straightStride)
                         + diagonal * (x + y) * 0.7071068f * 3f) / (cardinal + diagonal);
        float stride = Mathf.Lerp(walkStride, jogStride, jog);
        float duration = Mathf.Lerp(Mathf.Lerp(3f, 32f / 30f, walk), 24f / 30f, jog);
        float frequency = speed / (walk * stride);
        float cadence = Mathf.Lerp(1f, duration * frequency, Mathf.SmoothStep(0f, 1f, walk));
        animator.SetFloat(CombatMoveXHash, direction.x);
        animator.SetFloat(CombatMoveYHash, direction.y);
        animator.SetFloat(CombatGaitHash, walk + jog);
        animator.SetFloat(CombatCadenceHash, cadence);
    }

    private void UpdateLocomotionParameters(
        PlayerMovement.PostureState posture,
        float horizontalSpeed,
        bool grounded)
    {
        float deltaTime = Time.deltaTime;

        switch (posture)
        {
            case PlayerMovement.PostureState.EnteringCrouch:

                // Preserve the outgoing standing locomotion
                // blend parameter throughout crouch entry.
                //
                // Do not reset Speed to zero here.
                // Resetting it would immediately switch the
                // outgoing blend tree to its idle pose,
                // causing the arms and hands to snap.

                // Prepare the incoming crouch locomotion
                // blend tree for a stationary entry.
                animator.SetFloat(CrouchSpeedHash, 0f);

                break;

            case PlayerMovement.PostureState.ExitingCrouch:

                // Preserve the outgoing crouch locomotion
                // blend parameter throughout crouch exit.
                //
                // Prepare standing locomotion for a
                // stationary recovery.
                animator.SetFloat(SpeedHash, 0f);

                break;

            case PlayerMovement.PostureState.Crouched:

                float crouchAnimationSpeed = grounded
                    ? CalculateCrouchAnimationSpeed(
                        horizontalSpeed)
                    : 0f;

                float airborneStandingSpeed = grounded
                    ? 0f
                    : CalculateAnimationSpeed(
                        horizontalSpeed);

                animator.SetFloat(
                    SpeedHash,
                    airborneStandingSpeed,
                    dampingTime,
                    deltaTime);

                animator.SetFloat(
                    CrouchSpeedHash,
                    crouchAnimationSpeed,
                    crouchDampingTime,
                    deltaTime);

                break;

            case PlayerMovement.PostureState.Standing:
            default:

                float standingAnimationSpeed =
                    CalculateAnimationSpeed(
                        horizontalSpeed);

                animator.SetFloat(
                    SpeedHash,
                    standingAnimationSpeed,
                    grounded ? (standingAnimationSpeed < animator.GetFloat(SpeedHash) ? groundedStoppingDamping : groundedLocomotionDamping) : dampingTime,
                    deltaTime);

                animator.SetFloat(
                    CrouchSpeedHash,
                    0f,
                    crouchDampingTime,
                    deltaTime);

                break;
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

        if (movement.ShortLandingSequence !=
            lastShortLandingSequence)
        {
            lastShortLandingSequence =
                movement.ShortLandingSequence;

            animator.ResetTrigger(ShortLandingHash);
            animator.SetTrigger(ShortLandingHash);
        }

        if (IsSpawned && IsOwner)
        {
            networkShortLandingSequence.Value =
                movement.ShortLandingSequence;

            networkGrounded.Value = grounded;

            networkVerticalVelocity.Value =
                verticalVelocity;

            networkMovingJump.Value = movingJump;

            networkHardLanding.Value = hardLanding;

            networkJumpSequence.Value =
                movement.JumpSequence;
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

        if (networkShortLandingSequence.Value !=
            lastShortLandingSequence)
        {
            lastShortLandingSequence =
                networkShortLandingSequence.Value;

            animator.ResetTrigger(ShortLandingHash);
            animator.SetTrigger(ShortLandingHash);
        }
    }

    private void ApplyAirborneParameters(
        bool grounded,
        float verticalVelocity,
        bool movingJump,
        bool isHardLanding,
        bool jumped)
    {
        animator.SetBool(
            GroundedHash,
            grounded);

        animator.SetFloat(
            VerticalVelocityHash,
            verticalVelocity);

        animator.SetBool(
            MovingJumpHash,
            movingJump);

        animator.SetBool(
            HardLandingHash,
            isHardLanding);

        if (jumped)
        {
            animator.ResetTrigger(ShortLandingHash);
            animator.ResetTrigger(JumpHash);
            animator.SetTrigger(JumpHash);
        }
    }

    private void UpdateRemoteCrouchCollider()
    {
        if (!IsSpawned ||
            IsOwner ||
            remoteController == null)
        {
            return;
        }

        remoteCrouchAmount = Mathf.SmoothDamp(
            remoteCrouchAmount,
            networkCrouchAmount.Value,
            ref remotePostureVelocity,
            Mathf.Max(0.01f, remotePostureSmoothTime),
            Mathf.Infinity,
            Time.deltaTime);

        ApplyRemoteCollider(remoteCrouchAmount);
    }

    private void ApplyRemoteCollider(float amount)
    {
        if (remoteController == null)
            return;

        float minimumHeight = Mathf.Clamp(
            crouchHeight,
            remoteController.radius * 2f,
            standingHeight);

        float newHeight = Mathf.Lerp(
            standingHeight,
            minimumHeight,
            Mathf.Clamp01(amount));

        Vector3 newCenter = standingCenter;

        newCenter.y -=
            (standingHeight - newHeight) * 0.5f;

        remoteController.stepOffset = Mathf.Min(
            standingStepOffset,
            newHeight);

        if (Mathf.Abs(
            remoteController.height - newHeight) > 0.0001f)
        {
            remoteController.height = newHeight;
            remoteController.center = newCenter;
        }
    }

    private float CalculateCrouchAnimationSpeed(float speed)
    {
        if (speed <= idleThreshold)
            return 0f;

        return Mathf.Clamp01(
            speed / Mathf.Max(0.01f, crouchSpeed)) * 1.5f;
    }

    private float CalculateAnimationSpeed(float speed)
    {
        if (speed <= idleThreshold)
            return 0f;

        if (speed <= walkSpeed)
        {
            return Mathf.InverseLerp(
                0f,
                walkSpeed,
                speed);
        }

        if (speed <= jogSpeed)
        {
            return 1f + Mathf.InverseLerp(
                walkSpeed,
                jogSpeed,
                speed);
        }

        return 2f + Mathf.InverseLerp(
            jogSpeed,
            sprintSpeed,
            speed);
    }
}
