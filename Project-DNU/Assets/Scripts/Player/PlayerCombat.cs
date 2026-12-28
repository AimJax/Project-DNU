using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

// Gameplay owns phase progression. Animator states are presentation only.
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject), typeof(PlayerMovement), typeof(PlayerInput))]
[DefaultExecutionOrder(-50)]
public sealed class PlayerCombat : NetworkBehaviour
{
    private enum Phase : byte
    {
        Stowed, Drawing, Relaxed, Stowing, QuickLight, QuickHeavy,
        Light, Heavy, Recovery, ExitCombat
    }

    [SerializeField, Min(0.05f)] private float heavyHoldSeconds = 0.2f;
    private readonly NetworkVariable<byte> networkPhase = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Phase offlinePhase;
    private Phase Current => IsSpawned ? (Phase)networkPhase.Value : offlinePhase;
    private float remaining;
    private PlayerInput input;
    private PlayerMovement movement;
    private PlayerAnimation presentation;
    private CombatHealth health;
    private Animator animator;
    private bool charging;
    private float pressedAt;
    private bool previousAttack;
    private bool previousDraw;
    private bool inputReady;
    private int presented = -1;

    [Header("Shortsword presentation (prototype equipment)")]
    [SerializeField] private Transform sword;
    [SerializeField] private Transform handSocket;
    private Transform hipSeat;
    private static readonly int DrawState = Animator.StringToHash("Base Layer.ShortswordHandling.NormalDraw");
    private static readonly int QuickState = Animator.StringToHash("Base Layer.ShortswordHandling.QuickDraw");
    private static readonly int StowState = Animator.StringToHash("Base Layer.ShortswordHandling.StowWeapon");

    public bool WeaponDrawn => Current != Phase.Stowed && Current != Phase.Drawing &&
        Current != Phase.QuickLight && Current != Phase.QuickHeavy;
    public bool IsBusy => Current != Phase.Stowed && Current != Phase.Relaxed;
    public bool InCombat => Current == Phase.Light || Current == Phase.Heavy ||
        Current == Phase.Recovery;

    private void Awake()
    {
        input = GetComponent<PlayerInput>();
        movement = GetComponent<PlayerMovement>();
        presentation = GetComponent<PlayerAnimation>();
        health = GetComponent<CombatHealth>();
        animator = GetComponentInChildren<Animator>(true);
        if (animator != null && animator.isHuman && sword != null && handSocket != null)
        {
            Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips != null)
            {
                hipSeat = new GameObject("Shortsword_Seat").transform;
                hipSeat.SetParent(hips, false);
                // Blender evaluated bone-relative seat, reflected across X.
                // Same conversion reproduces the existing calibrated hand socket.
                hipSeat.localPosition = new Vector3(-0.27000023f, 0.1329999f, 0.06499998f);
                hipSeat.localRotation = new Quaternion(0.73182559f, -0.12252461f, 0.67030145f, -0.01072382f);
                AttachSword(hipSeat);
            }
        }
    }

    public override void OnNetworkSpawn()
    {
        presented = -1;
        inputReady = false;
        if (IsServer)
            SetPhase(Phase.Stowed);
    }

    public override void OnNetworkDespawn()
    {
        offlinePhase = Phase.Stowed;
        presented = -1;
        inputReady = false;
        charging = false;
    }

    private bool Offline => !IsSpawned &&
        (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening);

    private void Update()
    {
        if (Offline || (IsSpawned && IsServer))
            AdvancePhase();

        if (Offline || (IsSpawned && IsOwner))
            ReadInput();
        else
        {
            inputReady = false;
            charging = false;
        }

        PresentPhase();
    }

    private void LateUpdate()
    {
        if (hipSeat == null || sword == null || handSocket == null || animator == null)
            return;
        bool inHand;
        switch (Current)
        {
            case Phase.Stowed: inHand = false; break;
            case Phase.Drawing: inHand = ReachedTransfer(DrawState, 10f / 24f); break;
            case Phase.QuickLight:
            case Phase.QuickHeavy: inHand = ReachedTransfer(QuickState, 5f / 11f); break;
            case Phase.Stowing: inHand = !ReachedTransfer(StowState, 15f / 24f); break;
            default: inHand = true; break;
        }
        AttachSword(inHand ? handSocket : hipSeat);
    }

    private bool ReachedTransfer(int state, float threshold)
    {
        if (animator.IsInTransition(0))
        {
            AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(0);
            if (next.fullPathHash == state)
                return next.normalizedTime >= threshold;
        }
        AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(0);
        return current.fullPathHash == state && current.normalizedTime >= threshold;
    }

    private void AttachSword(Transform seat)
    {
        if (sword.parent == seat)
            return;
        sword.SetParent(seat, false);
        sword.localPosition = Vector3.zero;
        sword.localRotation = Quaternion.identity;
        sword.localScale = Vector3.one;
    }

    private bool CanStart()
    {
        if (health != null && health.IsDead)
            return false;
        if (IsSpawned && !IsOwner)
            return presentation != null && presentation.CanStartRemoteCombat;
        return movement.enabled && movement.IsPhysicallyGrounded &&
            movement.CurrentPosture == PlayerMovement.PostureState.Standing &&
            !movement.IsRecoveringFromHardLanding;
    }

    private void ReadInput()
    {
        if (!input.isActiveAndEnabled || !input.inputIsActive ||
            input.currentActionMap == null || input.currentActionMap.name != "Gameplay")
        {
            inputReady = false;
            charging = false;
            return;
        }

        // Only paired devices: no Keyboard.current / Gamepad.current.
        bool attack = false;
        bool draw = false;
        foreach (InputDevice device in input.devices)
        {
            if (device is Keyboard keyboard)
                draw |= keyboard.rKey.isPressed;
            else if (device is Mouse mouse && Cursor.lockState == CursorLockMode.Locked)
                attack |= mouse.leftButton.isPressed;
            else if (device is Gamepad pad)
            {
                draw |= pad.dpad.up.isPressed;
                attack |= pad.rightTrigger.isPressed;
            }
        }

        if (!inputReady)
        {
            previousAttack = attack;
            previousDraw = draw;
            inputReady = true;
            return;
        }

        if (IsBusy || !CanStart())
            charging = false;
        else if (draw && !previousDraw)
        {
            charging = false;
            Request(0);
        }
        else
        {
            if (attack && !previousAttack)
            {
                charging = true;
                pressedAt = Time.unscaledTime;
            }
            if (charging && Time.unscaledTime - pressedAt >= heavyHoldSeconds)
            {
                charging = false;
                Request(2);
            }
            else if (charging && !attack)
            {
                charging = false;
                Request(1);
            }
        }

        previousAttack = attack;
        previousDraw = draw;
    }

    private void Request(byte action)
    {
        if (Offline || (IsSpawned && IsServer))
            Accept(action);
        else if (IsSpawned && IsOwner)
            RequestCombatRpc(action);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestCombatRpc(byte action)
    {
        Accept(action);
    }

    private void Accept(byte action)
    {
        if (action > 2 || IsBusy || !CanStart())
            return;
        if (action == 0)
            SetPhase(Current == Phase.Stowed ? Phase.Drawing : Phase.Stowing);
        else if (Current == Phase.Stowed)
            SetPhase(action == 1 ? Phase.QuickLight : Phase.QuickHeavy);
        else
            SetPhase(action == 1 ? Phase.Light : Phase.Heavy);
    }

    private void SetPhase(Phase phase)
    {
        if (IsSpawned)
            networkPhase.Value = (byte)phase;
        else
            offlinePhase = phase;

        switch (phase)
        {
            case Phase.Drawing:
            case Phase.Stowing: remaining = 0.8f; break;
            case Phase.QuickLight:
            case Phase.QuickHeavy: remaining = 0.367f; break;
            case Phase.Light: remaining = 0.633f; break;
            case Phase.Heavy: remaining = 2.4f; break;
            case Phase.Recovery: remaining = 0.7f; break;
            case Phase.ExitCombat: remaining = 0.6f; break;
            default: remaining = 0f; break;
        }
    }

    private void AdvancePhase()
    {
        if (Current != Phase.Stowed && health != null && health.IsDead)
        {
            SetPhase(Phase.Stowed);
            return;
        }
        if (!IsBusy)
            return;
        remaining -= Time.deltaTime;
        if (remaining > 0f)
            return;
        switch (Current)
        {
            case Phase.Drawing: SetPhase(Phase.Relaxed); break;
            case Phase.Stowing: SetPhase(Phase.Stowed); break;
            case Phase.QuickLight: SetPhase(Phase.Light); break;
            case Phase.QuickHeavy: SetPhase(Phase.Heavy); break;
            case Phase.Light: SetPhase(Phase.Recovery); break;
            case Phase.Heavy:
            case Phase.Recovery: SetPhase(Phase.ExitCombat); break;
            case Phase.ExitCombat: SetPhase(Phase.Relaxed); break;
        }
    }

    private void PresentPhase()
    {
        if (animator == null || presented == (int)Current)
            return;
        bool initial = presented < 0;
        presented = (int)Current;
        animator.SetBool("WeaponDrawn", WeaponDrawn);
        animator.SetBool("InCombat", InCombat);
        animator.SetInteger("AttackIndex", 0);
        animator.ResetTrigger("Attack");
        animator.ResetTrigger("DrawWeapon");
        animator.ResetTrigger("QuickDraw");
        animator.ResetTrigger("StowWeapon");
        string state;
        float blend = 0.05f;
        switch (Current)
        {
            case Phase.Stowed:
                if (initial) return;
                state = "Base Layer.Locomotion"; blend = 0.08f; break;
            case Phase.Drawing: state = "Base Layer.ShortswordHandling.NormalDraw"; break;
            case Phase.Relaxed: state = "Base Layer.ShortswordHandling.RelaxedLocomotion"; blend = 0.08f; break;
            case Phase.Stowing: state = "Base Layer.ShortswordHandling.StowWeapon"; break;
            case Phase.QuickLight:
            case Phase.QuickHeavy: state = "Base Layer.ShortswordHandling.QuickDraw"; break;
            case Phase.Light: state = "Base Layer.ShortswordCombat.LightAttack01"; blend = 0.02f; break;
            case Phase.Heavy: state = "Base Layer.ShortswordCombat.HeavyAttack01"; blend = 0.02f; break;
            case Phase.Recovery: state = "Base Layer.ShortswordCombat.Recovery01"; blend = 0.0333f; break;
            default: state = "Base Layer.ShortswordCombat.ExitCombat"; break;
        }
        animator.CrossFadeInFixedTime(Animator.StringToHash(state), blend, 0, 0f);
    }
}
