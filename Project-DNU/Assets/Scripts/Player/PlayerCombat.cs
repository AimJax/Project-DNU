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
        Light, Heavy, Recovery, ExitCombat, Light2, Light3, Recovery2, Ready, HeavyRepeat
    }

    [SerializeField, Min(0.05f)] private float heavyHoldSeconds = 0.2f;
    private readonly NetworkVariable<byte> networkPhase = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Phase offlinePhase;
    private Phase Current => IsSpawned ? (Phase)networkPhase.Value : offlinePhase;
    [SerializeField, Min(1f)] private float combatInactivityTimeout = 15f;
    private float remaining;
    private float phaseDuration;
    private byte queuedAttack;
    private bool CanBufferAttack => Current == Phase.Light || Current == Phase.Light2 ||
        Current == Phase.Light3 || (Current == Phase.Heavy || Current == Phase.HeavyRepeat) || Current == Phase.Recovery || Current == Phase.Recovery2;
    private float lungeDistance;
    private int motionPhase = -1;
    private float motionProgress;
    private float PhaseFrame => Mathf.Max(0f, (phaseDuration - remaining) * 30f);
    public bool AttackActive => (Current == Phase.Light && PhaseFrame >= 10f && PhaseFrame < 15f) ||
        (Current == Phase.Light2 && PhaseFrame >= 6f && PhaseFrame < 11f) ||
        (Current == Phase.Light3 && PhaseFrame >= 10f && PhaseFrame < 16f) ||
        ((Current == Phase.Heavy || Current == Phase.HeavyRepeat) && PhaseFrame >= 35f && PhaseFrame < 41f);
    public bool RecoveryCancelable => (Current == Phase.Recovery || Current == Phase.Recovery2) && PhaseFrame >= 8f ||
        Current == Phase.Light3 && PhaseFrame >= 26f || (Current == Phase.Heavy || Current == Phase.HeavyRepeat) && PhaseFrame >= 55f;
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
    private static readonly int DrawState = Animator.StringToHash("Weapon Handling.NormalDraw");
    private static readonly int QuickState = Animator.StringToHash("Base Layer.ShortswordHandling.QuickDraw");
    private static readonly int StowState = Animator.StringToHash("Weapon Handling.StowWeapon");

    public bool WeaponDrawn => Current != Phase.Stowed && Current != Phase.Drawing &&
        Current != Phase.QuickLight && Current != Phase.QuickHeavy;
    public bool MovementCommitted => IsBusy && Current != Phase.Drawing && Current != Phase.Stowing && Current != Phase.ExitCombat;
    private bool Handling => Current == Phase.Drawing || Current == Phase.Stowing || Current == Phase.ExitCombat;
    private int handlingLayer = -1;
    private int footworkLayer = -1;
    private float footworkWeight;
    private float footworkElapsed;
    private float footworkTravelRatio = 1f;
    private static readonly int FootworkTime = Animator.StringToHash("AttackStepTime");
    private float footworkSample;
    private float footworkFilteredTravel = 1f;

    private float handlingWeight;
    private float handlingFadeFrom;
    private float handlingFadeTo;
    private float handlingFadeElapsed;
    private float handlingFadeDuration = 0.15f;
    private Phase lastHandlingPhase;

    private void FadeHandling(float target, float duration)
    {
        handlingFadeFrom = handlingWeight;
        handlingFadeTo = target;
        handlingFadeElapsed = 0f;
        handlingFadeDuration = Mathf.Max(0.001f, duration);
    }
    public bool IsBusy => Current != Phase.Stowed && Current != Phase.Relaxed && Current != Phase.Ready;
    public bool InCombat => Current == Phase.Ready || Current == Phase.Light || (Current == Phase.Heavy || Current == Phase.HeavyRepeat) ||
        Current == Phase.Recovery || Current == Phase.Recovery2 || Current == Phase.Light2 || Current == Phase.Light3;

    private void Awake()
    {
        input = GetComponent<PlayerInput>();
        movement = GetComponent<PlayerMovement>();
        presentation = GetComponent<PlayerAnimation>();
        health = GetComponent<CombatHealth>();
        animator = GetComponentInChildren<Animator>(true);
        if (animator != null)
        {
            handlingLayer = animator.GetLayerIndex("Weapon Handling");
            footworkLayer = animator.GetLayerIndex("Attack Footwork");
        }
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
        UpdateAttackFootwork();
        if (handlingLayer >= 0)
        {
            handlingFadeElapsed += Time.deltaTime;
            float t = Mathf.Clamp01(handlingFadeElapsed / handlingFadeDuration);
            handlingWeight = Mathf.Lerp(handlingFadeFrom, handlingFadeTo, Mathf.SmoothStep(0f, 1f, t));
            animator.SetLayerWeight(handlingLayer, handlingWeight);
        }
    }

    private void UpdateAttackFootwork()
    {
        if (footworkLayer < 0) return;
        footworkElapsed += Time.deltaTime;
        float start, end, offset;
        switch (Current)
        {
            case Phase.Light: start = 8f; end = 15f; offset = 0f; break;
            case Phase.Light2: start = 5f; end = 11f; offset = 0.5f; break;
            case Phase.Light3: start = 8f; end = 16f; offset = 0f; break;
            case Phase.Heavy:
            case Phase.HeavyRepeat: start = 30f; end = 41f; offset = 0.5f; break;
            default:
                footworkWeight = Mathf.MoveTowards(footworkWeight, 0f, Time.deltaTime / 0.15f);
                animator.SetLayerWeight(footworkLayer, footworkWeight);
                return;
        }
        // Local displacement and presentation share the same phase-relative frame.
        // Observers use the presentation clock because they do not simulate movement.
        float frame = motionPhase == (int)Current && (Offline || IsOwner)
            ? motionProgress + Time.deltaTime * 30f : footworkElapsed * 30f;
        float progress = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start - 1f, end, frame));
        float envelope = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start - 4f, start, frame)) *
            (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(end, end + 7f, frame)));
        footworkFilteredTravel = Mathf.Lerp(footworkFilteredTravel, footworkTravelRatio,
            1f - Mathf.Exp(-Time.deltaTime / 0.08f));
        float target = envelope * footworkFilteredTravel;
        // Do not jump to a different stride pose while the previous step is visible.
        if (footworkWeight < 0.015f && envelope <= 0f)
            footworkSample = offset;
        else if (envelope > 0f)
        {
            float desired = offset + progress * 0.5f;
            float delta = Mathf.DeltaAngle(footworkSample * 360f, desired * 360f) / 360f;
            footworkSample += Mathf.Clamp(delta, -Time.deltaTime * 4f, Time.deltaTime * 4f);
        }
        animator.SetFloat(FootworkTime, Mathf.Repeat(footworkSample, 1f));
        footworkWeight = Mathf.MoveTowards(footworkWeight, target, Time.deltaTime / (target > footworkWeight ? 0.07f : 0.15f));
        animator.SetLayerWeight(footworkLayer, footworkWeight);
    }

    public void ReportAttackTravel(Vector3 requested, Vector3 actual)
    {
        if (requested.sqrMagnitude > 0.00000001f)
            footworkTravelRatio = Mathf.Clamp01(Vector3.Dot(actual, requested) / requested.sqrMagnitude);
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
        int layer = state == QuickState ? 0 : handlingLayer;
        if (layer < 0) return false;
        if (animator.IsInTransition(layer))
        {
            AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(layer);
            if (next.fullPathHash == state)
                return next.normalizedTime >= threshold;
        }
        AnimatorStateInfo current = animator.GetCurrentAnimatorStateInfo(layer);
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

        if ((!IsBusy || CanBufferAttack) && CanStart())
        {
            if (!IsBusy && draw && !previousDraw)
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
        }
        else
            charging = false;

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
        if (action > 2 || !CanStart())
            return;
        if (IsBusy)
        {
            // One pending attack, first valid input wins. Authority owns execution.
            if (CanBufferAttack && action != 0 && queuedAttack == 0)
                queuedAttack = action;
            return;
        }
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

        queuedAttack = 0;
        switch (phase)
        {
            case Phase.Drawing:
            case Phase.Stowing: remaining = 0.8f; break;
            case Phase.QuickLight:
            case Phase.QuickHeavy: remaining = 0.367f; break;
            case Phase.Light: remaining = 19f / 30f; break;
            case Phase.Light2: remaining = 15f / 30f; break;
            case Phase.Light3: remaining = 39f / 30f; break;
            case Phase.Heavy:
            case Phase.HeavyRepeat: remaining = 2.4f; break;
            case Phase.Recovery:
            case Phase.Recovery2: remaining = 0.7f; break;
            case Phase.ExitCombat: remaining = 0.6f; break;
            case Phase.Ready: remaining = Mathf.Max(1f, combatInactivityTimeout); break;
            default: remaining = 0f; break;
        }
        phaseDuration = remaining;
    }

    private void AdvancePhase()
    {
        if (Current != Phase.Stowed && health != null && health.IsDead)
        {
            SetPhase(Phase.Stowed);
            return;
        }
        if (Current == Phase.Ready)
        {
            remaining -= Time.deltaTime;
            if (remaining <= 0f) SetPhase(Phase.ExitCombat);
            return;
        }
        if (!IsBusy)
            return;
        remaining -= Time.deltaTime;
        if (queuedAttack != 0 && TryExecuteQueuedAttack()) return;
        if (remaining > 0f)
            return;
        switch (Current)
        {
            case Phase.Drawing: SetPhase(Phase.Relaxed); break;
            case Phase.Stowing: SetPhase(Phase.Stowed); break;
            case Phase.QuickLight: SetPhase(Phase.Light); break;
            case Phase.QuickHeavy: SetPhase(Phase.Heavy); break;
            case Phase.Light: SetPhase(Phase.Recovery); break;
            case Phase.Light2: SetPhase(Phase.Recovery2); break;
            case Phase.Light3:
            case Phase.Recovery2: SetPhase(Phase.Ready); break;
            case Phase.Heavy:
                if (queuedAttack == 2 && CanStart()) SetPhase(Phase.HeavyRepeat);
                else SetPhase(Phase.Ready);
                break;
            case Phase.HeavyRepeat:
                if (queuedAttack == 2 && CanStart()) SetPhase(Phase.Heavy);
                else SetPhase(Phase.Ready);
                break;
            case Phase.Recovery: SetPhase(Phase.Ready); break;
            case Phase.ExitCombat: SetPhase(Phase.Relaxed); break;
        }
    }

    private bool TryExecuteQueuedAttack()
    {
        float frame = PhaseFrame;
        bool open = Current == Phase.Light ? frame >= 18f :
            Current == Phase.Light2 ? frame >= 14f : RecoveryCancelable;
        if (!open) return false;
        if (!CanStart()) { queuedAttack = 0; return false; }
        Phase next = queuedAttack == 2 ? Phase.Heavy :
            Current == Phase.Light || Current == Phase.Recovery ? Phase.Light2 :
            Current == Phase.Light2 || Current == Phase.Recovery2 ? Phase.Light3 : Phase.Light;
        if (Current == Phase.Heavy && next == Phase.Heavy) next = Phase.HeavyRepeat;
        SetPhase(next);
        return true;
    }

    // Called once by the locally controlled movement controller. No root motion.
    public Vector3 ConsumeAttackDisplacement(float deltaTime)
    {
        if (motionPhase != (int)Current)
        {
            motionPhase = (int)Current;
            motionProgress = 0f;
            lungeDistance = 0f;
        }
        float start, end, distance;
        switch (Current)
        {
            case Phase.Light: start = 8f; end = 15f; distance = 0.35f; break;
            case Phase.Light2: start = 5f; end = 11f; distance = 0.25f; break;
            case Phase.Light3: start = 8f; end = 16f; distance = 0.45f; break;
            case Phase.HeavyRepeat:
            case Phase.Heavy: start = 30f; end = 41f; distance = 0.60f; break;
            default: return Vector3.zero;
        }
        motionProgress += deltaTime * 30f;
        float t = Mathf.InverseLerp(start, end, motionProgress);
        float target = distance * Mathf.SmoothStep(0f, 1f, t);
        float step = Mathf.Max(0f, target - lungeDistance);
        lungeDistance = target;
        return transform.forward * step;
    }

    private static readonly int LocomotionState = Animator.StringToHash("Base Layer.Locomotion");
    private static readonly int RelaxedState = Animator.StringToHash("Base Layer.ShortswordHandling.RelaxedLocomotion");
    private static readonly int ReadyState = Animator.StringToHash("Base Layer.ShortswordCombat.CombatIdle");

    private void BlendLocomotion(int target, float blendSeconds)
    {
        AnimatorStateInfo source = animator.GetCurrentAnimatorStateInfo(0);
        if (animator.IsInTransition(0))
        {
            AnimatorStateInfo next = animator.GetNextAnimatorStateInfo(0);
            if (next.fullPathHash == target) return;
            if (IsLocomotionState(next.fullPathHash)) source = next;
        }
        else if (source.fullPathHash == target) return;

        // CrossFade takes a normalized destination offset, unlike CrossFadeInFixedTime.
        float stride = IsLocomotionState(source.fullPathHash)
            ? Mathf.Repeat(source.normalizedTime, 1f) : 0f;
        float normalizedBlend = blendSeconds / Mathf.Max(0.01f, source.length);
        animator.CrossFade(target, normalizedBlend, 0, stride);
    }

    private static bool IsLocomotionState(int state) =>
        state == LocomotionState || state == RelaxedState || state == ReadyState;

    private void PresentPhase()
    {
        if (animator == null || presented == (int)Current)
            return;
        bool initial = presented < 0;
        Phase previous = initial ? Phase.Stowed : (Phase)presented;
        presented = (int)Current;
        footworkElapsed = 0f;
        footworkTravelRatio = 1f;
        animator.SetBool("WeaponDrawn", WeaponDrawn);
        animator.SetBool("InCombat", InCombat);
        animator.SetInteger("AttackIndex", 0);
        animator.ResetTrigger("Attack");
        animator.ResetTrigger("DrawWeapon");
        animator.ResetTrigger("QuickDraw");
        animator.ResetTrigger("StowWeapon");
        if (handlingLayer >= 0 && !Handling)
        {
            if (MovementCommitted)
            {
                // Never let the handling overlay override a committed attack.
                handlingWeight = 0f;
                FadeHandling(0f, 0.001f);
                animator.SetLayerWeight(handlingLayer, 0f);
            }
            else
            {
                FadeHandling(0f, lastHandlingPhase == Phase.Drawing ? 0.22f : 0.25f);
            }
        }
        if (Handling && handlingLayer >= 0)
        {
            lastHandlingPhase = Current;
            FadeHandling(1f, Current == Phase.ExitCombat ? 0.18f : 0.15f);
            string overlay = Current == Phase.Drawing ? "NormalDraw" : Current == Phase.Stowing ? "StowWeapon" : "ExitCombat";
            string baseState = Current == Phase.Stowing ? "Base Layer.Locomotion" : "Base Layer.ShortswordHandling.RelaxedLocomotion";
            BlendLocomotion(Animator.StringToHash(baseState), Current == Phase.ExitCombat ? 0.18f : 0.15f);
            int overlayState = Animator.StringToHash("Weapon Handling." + overlay);
            if (handlingWeight > 0.001f)
                animator.CrossFadeInFixedTime(overlayState, 0.10f, handlingLayer, 0f);
            else
                animator.Play(overlayState, handlingLayer, 0f);
            return;
        }
        string state;
        float blend = 0.05f;
        switch (Current)
        {
            case Phase.Stowed:
                if (initial) return;
                state = "Base Layer.Locomotion"; blend = 0.08f; break;
            case Phase.Drawing: state = "Base Layer.ShortswordHandling.NormalDraw"; break;
            case Phase.Ready: state = "Base Layer.ShortswordCombat.CombatIdle"; blend = 0.05f; break;
            case Phase.Relaxed: state = "Base Layer.ShortswordHandling.RelaxedLocomotion"; blend = 0.08f; break;
            case Phase.Stowing: state = "Base Layer.ShortswordHandling.StowWeapon"; break;
            case Phase.QuickLight:
            case Phase.QuickHeavy: state = "Base Layer.ShortswordHandling.QuickDraw"; break;
            case Phase.Light: state = "Base Layer.ShortswordCombat.LightAttack01"; blend = 0.02f; break;
            case Phase.Light2: state = "Base Layer.ShortswordCombat.LightAttack02"; blend = 0.02f; break;
            case Phase.Light3: state = "Base Layer.ShortswordCombat.LightAttack03"; blend = 0.02f; break;
            case Phase.Recovery2: state = "Base Layer.ShortswordCombat.Recovery02"; blend = 0.0333f; break;
            case Phase.HeavyRepeat:
            case Phase.Heavy: state = "Base Layer.ShortswordCombat.HeavyAttack01"; blend = 0.02f; break;
            case Phase.Recovery: state = "Base Layer.ShortswordCombat.Recovery01"; blend = 0.0333f; break;
            default: state = "Base Layer.ShortswordCombat.ExitCombat"; break;
        }
        // Preserve authored consecutive light links and quickdraw handoffs.
        // Other attacks need a longer pose blend, not a delayed gameplay phase.
        bool light = Current == Phase.Light || Current == Phase.Light2 || Current == Phase.Light3;
        bool heavy = Current == Phase.Heavy || Current == Phase.HeavyRepeat;
        if (light || heavy)
        {
            bool authoredLink = (previous == Phase.Light && Current == Phase.Light2) ||
                (previous == Phase.Light2 && Current == Phase.Light3) ||
                (previous == Phase.QuickLight && Current == Phase.Light) ||
                (previous == Phase.QuickHeavy && Current == Phase.Heavy);
            if (!authoredLink)
                blend = heavy ? 0.18f : 0.12f;
        }
        else if (Current == Phase.Ready)
            blend = 0.14f;
        int target = Animator.StringToHash(state);
        if (IsLocomotionState(target))
            BlendLocomotion(target, blend);
        else
            animator.CrossFadeInFixedTime(target, blend, 0, 0f);
    }
}
