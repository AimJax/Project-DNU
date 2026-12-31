using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

// Gameplay owns phase progression. Animator states are presentation only.
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject), typeof(PlayerMovement), typeof(PlayerInput))]
[DefaultExecutionOrder(-50)]
public sealed partial class PlayerCombat : NetworkBehaviour
{
    private enum Phase : byte
    {
        Stowed, Drawing, Relaxed, Stowing, QuickLight, QuickHeavy,
        Light, Heavy, Recovery, ExitCombat, Light2, Light3, Recovery2, Ready, HeavyRepeat,
        Parry, BlockEnter, BlockIdle, BlockExit, BlockReaction, ParryReaction,
        DodgeForward, DodgeForwardRight, DodgeRight, DodgeBackwardRight, DodgeBackward, DodgeBackwardLeft, DodgeLeft, DodgeForwardLeft,
        DodgeRollForward, DodgeRollForwardRight, DodgeRollRight, DodgeRollBackwardRight, DodgeRollBackward, DodgeRollBackwardLeft, DodgeRollLeft, DodgeRollForwardLeft,
        GuardQuickDraw, GuardBreak, GuardBreakUnarmed,
        HitReactionFront, HitReactionBack, HitReactionLeft, HitReactionRight,
        HeavyStagger, KnockdownFront, KnockdownBack, GetUpFront, GetUpBack, DeathFront, DeathBack,
        Riposte, ParriedRecoil, BlockedRecoil
    }

    [SerializeField, Min(0.05f)] private float heavyHoldSeconds = 0.2f;
    private readonly NetworkVariable<byte> networkPhase = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Phase offlinePhase;
    private Phase Current => IsSpawned ? (Phase)networkPhase.Value : offlinePhase;
    [SerializeField, Min(1f)] private float combatReadyTimeoutSeconds = 5f;
    [Header("Riposte")]
    [SerializeField, Min(1f)] private float riposteDamage = 75;
    [SerializeField, Min(1.75f)] private float riposteRange = 2.4f;
    [SerializeField, Range(0.85f, 1.2f)] private float ripostePlayback = 1;
    [SerializeField, Range(5, 75)] private float riposteHalfAngle = 60;
#if UNITY_EDITOR || DEBUG
    private SwordDefinition PairSword => Equipment;
#else
    private SwordDefinition PairSword => null;
#endif
    private float PairDistance => PairSword ? PairSword.pairDistance : 1.24f;
    private CombatHealth victim;
    private bool connected;
    internal bool PerformingRiposte => Current == Phase.Riposte;
    internal bool CanReceiveRiposte => isActiveAndEnabled && IsGuardBrokenPhase && !ReactionActive;
    internal bool Paired => health != null && health.InPair;
    private static Vector3 Flat(Vector3 v) { v.y = 0; return v; }

    internal float GuardTimeLeft => IsGuardBrokenPhase ? remaining : 0;
    private const float PairSpeedLimit = 4f;
    private CombatHealth queuedTarget, inspectedTarget;
    private bool queuedLocked;
    private double lastLight = -10, queuedLightAt = -10;
    private bool blockedPending, showingBrokenIdle;
    private Phase blockedStrike;
    private float blockedCancelFrame;
    private string riposteReason = "none", alignmentResult = "-", remoteRiposte = "";

    private bool RiposteWindow
    {
        get
        {
            if (HitstopActive) return false;
            if (Current == Phase.Ready || Current == Phase.Relaxed ||
                Current == Phase.Recovery || Current == Phase.Recovery2) return true;
            if (Current == Phase.BlockedRecoil) return PhaseFrame >= blockedCancelFrame;
            if (!IsStrikePhase || !GetHitWindow(out _, out float end, out _)) return false;
            return PhaseFrame >= end && (!previousBladeValid || previousBladePhase != (int)Current ||
                previousBladeFrame >= end);
        }
    }

    private string CheckRiposte(CombatHealth target)
    {
        if (target == null || target == health || target.IsSpawned != IsSpawned) return "invalid target";
        if (!target.IsPostureBroken) return "guard intact";
        if (!target.ValidVictim) return target.BreakRejection;
        Vector3 delta = target.transform.position - transform.position;
        Vector3 flat = Flat(delta);
        float distance = flat.magnitude;
        if (distance < .001f || distance > riposteRange || Mathf.Abs(delta.y) > .19f) return "range / height";
        if (Vector3.Angle(transform.forward, flat) > riposteHalfAngle ||
            Vector3.Angle(target.transform.forward, -flat) > 70) return "facing";
        if (BlockedByEnvironment(transform.position + Vector3.up, target.transform.position + Vector3.up, target.transform))
            return "obstructed";

        float travel = Mathf.Abs(distance - PairDistance);
        float available = CombatHealth.Contact / ripostePlayback - (IsSpawned ? .07f : .035f);
        if (travel > PairSpeedLimit * available) return "alignment time";
        var body = GetComponent<CharacterController>();
        if (body == null || !body.enabled) return "capsule disabled";
        Vector3 center = transform.TransformPoint(body.center);
        Vector3 extent = Vector3.up * Mathf.Max(0, body.height * .5f - body.radius);
        Vector3 step = flat.normalized * Mathf.Sign(distance - PairDistance);
        if (travel > .01f && Physics.CapsuleCast(center - extent, center + extent, body.radius * .96f,
            step, travel, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return "alignment blocked";
        return null;
    }

    private CombatHealth FindRiposte(CombatHealth selected, bool locked)
    {
        inspectedTarget = selected;
        if (locked)
        {
            string failure = CheckRiposte(selected);
            if (failure == null) return selected;
            riposteReason = failure;
            return null;
        }
        int count = gameObject.scene.GetPhysicsScene().OverlapSphere(transform.position + Vector3.up,
            riposteRange, assistHits, hurtboxMask, QueryTriggerInteraction.Collide);
        CombatHealth best = null;
        float bestScore = float.MaxValue, nearest = float.MaxValue;
        riposteReason = "no candidate";
        for (int i = 0; i < count; i++)
        {
            var box = assistHits[i].GetComponent<CombatHurtbox>();
            if (box == null || box.CharacterRoot == null || box.CharacterRoot == transform) continue;
            var candidate = box.CharacterRoot.GetComponent<CombatHealth>();
            if (candidate == null || best == candidate || inspectedTarget == candidate) continue;
            Vector3 delta = Flat(candidate.transform.position - transform.position);
            float score = Vector3.Angle(transform.forward, delta) + 12 * delta.magnitude;
            string failure = CheckRiposte(candidate);
            if (failure != null)
            {
                if (score < nearest) { nearest = score; inspectedTarget = candidate; riposteReason = failure; }
                continue;
            }
            if (score < bestScore || (score == bestScore && string.CompareOrdinal(candidate.GetEntityId().ToString(), best.GetEntityId().ToString()) < 0))
            { best = candidate; bestScore = score; }
        }
        if (best != null) inspectedTarget = best;
        return best;
    }

    private string RiposteDebug()
    {
        var c = victim != null ? victim : inspectedTarget;
        Vector3 delta = c != null ? Flat(c.transform.position - transform.position) : Vector3.zero;
        string status = Paired ? "paired" : c == null ? "none" : CheckRiposte(c) ?? (RiposteWindow ? "eligible" : "wait");
        return $"Riposte {Current} | queued {queuedAttack == 1} | {status}\n" +
            $"{(c != null ? c.name : "-")} {delta.magnitude:F2}m {Vector3.Angle(transform.forward, delta):F0}deg " +
            $"broken {c != null && c.IsPostureBroken} {(c != null ? c.BreakTimeLeft : 0):F2}s\n" +
            $"Last: {riposteReason} | align: {alignmentResult}";
    }

    private bool TryRiposte(CombatHealth selected, bool locked, double tap)
    {
        if (!RiposteWindow || !WeaponDrawn || !bladeReady || health == null || guardHeld || Paired || !CanStart()) return false;
        var target = FindRiposte(selected, locked);
        if (target == null)
        {
#if UNITY_EDITOR || DEBUG
            DevConsole.RecordPhase(this,"Riposte rejected: " + riposteReason);
#endif
            if (riposteReason.StartsWith("alignment")) alignmentResult = riposteReason;
            return false;
        }
        if (tap < target.BrokenAt)
        {
            riposteReason = "pre-break combo";
#if UNITY_EDITOR || DEBUG
            DevConsole.RecordPhase(this, "Riposte rejected: " + riposteReason);
#endif
            return false;
        }
        riposteReason = "none";
        alignmentResult = "pending";
        // A losing simultaneous request must not fall through to a normal swing.
        if (target.InPair) { riposteReason = "claimed"; return true; }
        if (!TryPayAttack(Phase.Light)) { riposteReason = "stamina"; return true; }
        Vector3 facing = Flat(target.transform.position - transform.position).normalized;
        if (!target.TryClaim(health, facing, ripostePlayback, PairSword)) return true;
        victim = target;
        connected = false;
        Vector3 destination = target.transform.position - facing * PairDistance;
        pendingParryUntil = 0;
        bufferedDodge = 0;
        if (IsSpawned) pairGoal.Value = destination; else localGoal = destination;
        CancelTurn();
        SetPhase(Phase.Riposte);
        return true;
    }
    private readonly NetworkVariable<Vector3> pairGoal = new();
    private Vector3 localGoal;
    // The same owner that normally drives the capsule performs the short alignment sweep.
    internal Vector3 PairStep(float dt)
    {
        if (!Paired) return Vector3.zero;
        transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(health.PairForward), dt * 480);
        if (!PerformingRiposte || health.PairTime >= CombatHealth.Contact) return Vector3.zero;
        return Vector3.ClampMagnitude(Flat((IsSpawned ? pairGoal.Value : localGoal) - transform.position), dt * PairSpeedLimit);
    }
    private void ReleaseRiposte()
    {
        if (victim != null && victim.ClaimedBy(health)) victim.ReleasePair();
        victim = null;
        if (health != null) health.ReleasePair();
    }
    private void AdvanceRiposte()
    {
        if (connected && Paired && victim != null && victim.isActiveAndEnabled &&
            health.PairTime >= CombatHealth.Length)
            victim.FinishRiposte(health);
        if (victim == null || !victim.ClaimedBy(health) || !Paired ||
            !victim.isActiveAndEnabled || !victim.RiposteVictimActive || health.IsPostureBroken ||
            health.PairTime >= CombatHealth.Length)
        {
            ReleaseRiposte();
            SetPhase(Phase.Ready);
            return;
        }
        if (connected || health.PairTime < CombatHealth.Contact) return;
        Vector3 gap = victim.transform.position - transform.position;
        if (Flat(gap - health.PairForward * PairDistance).magnitude > .14f || Mathf.Abs(gap.y) > .2f ||
            Vector3.Angle(transform.forward, gap) > 12 || Vector3.Angle(victim.transform.forward, -gap) > 18 ||
            BlockedByEnvironment(transform.position + Vector3.up, victim.transform.position + Vector3.up, victim.transform) ||
            !victim.CriticalHit(health, riposteDamage * SwordMultiplier(SwordStat.RiposteDamage)))
        {
            alignmentResult = $"contact failed {gap.magnitude:F2}m";
            ReleaseRiposte();
            SetPhase(Phase.Ready);
            return;
        }
        alignmentResult = "contact OK";
        connected = true;
        Vector3 point = victim.transform.position + Vector3.up * 1.58f;
        if (IsSpawned) CriticalFeedbackRpc(); else CriticalFeedback();
        BeginDefensiveHitstop(CombatHealth.Freeze);
        victim.ReceiveImpact(gap.normalized, .82f);
        if (IsSpawned) ImpactPresentationRpc(point, gap.normalized, .78f * SwordMultiplier(SwordStat.CameraImpact));
        else PresentImpact(point, gap.normalized, .78f * SwordMultiplier(SwordStat.CameraImpact));
    }

    private readonly NetworkVariable<int> blockEvent = new();
    private int localBlock, shownBlock;
    private int BlockEvent => IsSpawned ? blockEvent.Value : localBlock;
    private static readonly string[] BlockNames = { "BlockReactionHigh", "BlockReactionLow", "BlockReactionLeft", "BlockReactionRight" };
    internal static int BlockSide(Vector3 localPoint, Vector3 incoming)
    {
        if (localPoint.y >= 1.85f) return 0;
        if (localPoint.y < 1.16f) return 1;
        if (Mathf.Abs(localPoint.x) > .13f) return localPoint.x < 0 ? 2 : 3;
        if (Mathf.Abs(incoming.x) > .22f) return incoming.x > 0 ? 2 : 3;
        return localPoint.y < 1.48f ? 1 : 0;
    }
    private void RecordBlock(Vector3 point, Vector3 incoming)
    {
        int code = ((BlockEvent & ~3) + 4) | BlockSide(transform.InverseTransformPoint(point),
            transform.InverseTransformDirection(incoming));
        if (IsSpawned) blockEvent.Value = code; else localBlock = code;
    }
    private bool parried;
    private readonly NetworkVariable<bool> recoveryPose = new();
    private bool localRecovery, shownRecovery;
    private void SetRecoveryPose(bool value)
    {
        if (IsSpawned) recoveryPose.Value = value; else localRecovery = value;
    }
    private bool tired, showingFatigue, wasPaired;
    private void PolishPresentation()
    {
        if (animator == null || health == null) return;
        if (Paired && (IsGuardBrokenPhase || (PerformingRiposte && !health.IsDead)))
        {
            wasPaired = true;
            showingBrokenIdle = shownRecovery = false;
            health.PresentPair(PerformingRiposte);
            return;
        }
        if (wasPaired)
        {
            wasPaired = false;
            if (IsGuardBrokenPhase) presented = -1;
        }
        bool recovery = IsGuardBrokenPhase && (IsSpawned ? recoveryPose.Value : localRecovery);
        bool vulnerable = IsGuardBrokenPhase && !recovery && attackPresentationElapsed >= .42f;
        if (vulnerable && !showingBrokenIdle)
            animator.CrossFadeInFixedTime("Base Layer.GuardBrokenIdle", .16f, 0, 0);
        showingBrokenIdle = vulnerable;
        if (recovery && !shownRecovery)
            animator.CrossFadeInFixedTime("Base Layer.GuardBreakRecovery", .10f, 0, 0);
        shownRecovery = recovery;
        tired = NormalizedStamina <= (tired ? .22f : .025f);
        bool eligible = (Current == Phase.Ready || Current == Phase.Relaxed) && !health.IsDead &&
            !health.IsPostureBroken && !ReactionActive && TurnCode == 0 &&
            presentation != null && presentation.CanShowFatigue;
        bool show = tired && eligible;
        if (show == showingFatigue) return;
        showingFatigue = show;
        if (show) animator.CrossFadeInFixedTime("Base Layer.ExhaustedIdle", .18f, 0, 0);
        else if (TurnCode == 0 && (Current == Phase.Ready || Current == Phase.Relaxed))
            animator.CrossFadeInFixedTime(Current == Phase.Ready || LockedCombatStance ? ReadyState : RelaxedState,
                .14f, 0, 0f);
    }

    private AudioClip criticalSound;
    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void CriticalFeedbackRpc() => CriticalFeedback();
    private void CriticalFeedback() => PresentDefenseFeedback(false, true);

    [Header("Stamina")]
    [SerializeField, Min(1f)] private float maxStamina = 100f;
    [SerializeField, Min(0f)] private float staminaRegenPerSecond = 20f;
    [SerializeField, Min(0f)] private float staminaRegenDelay = 0.8f;
    [SerializeField, Min(0f)] private float sprintStaminaPerSecond = 12f;
    [SerializeField, Min(0f)] private float lightStaminaCost = 8f;
    [SerializeField, Min(0f)] private float finalLightStaminaCost = 12f;
    [SerializeField, Min(0f)] private float heavyStaminaCost = 25f;
    [SerializeField, Min(0f)] private float quickstepStaminaCost = 12f;
    [SerializeField, Min(0f)] private float rollStaminaCost = 20f;
    [SerializeField, Min(0f)] private float parryStaminaCost = 5f;
    [SerializeField, Min(0f)] private float blockStaminaDamageScale = 0.35f;
    [SerializeField, Min(0f)] private float sprintResumeStamina = 15f;
    private readonly NetworkVariable<float> networkStamina = new NetworkVariable<float>(
        100f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> networkSprintExhausted = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Intent only: the owner never writes the stamina balance.
    private readonly NetworkVariable<bool> networkSprintIntent = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private float offlineStamina;
    private readonly NetworkVariable<bool> networkInfiniteStamina = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Owner, NetworkVariableWritePermission.Server);
    private bool offlineInfiniteStamina;
    private bool InfiniteStamina => (Application.isEditor || Debug.isDebugBuild) &&
        (IsSpawned ? networkInfiniteStamina.Value : offlineInfiniteStamina);

    private void ApplyInfiniteStaminaToggle()
    {
        if (!(Application.isEditor || Debug.isDebugBuild) || !(Offline || (IsSpawned && IsServer))) return;
        bool enabled = !InfiniteStamina;
        if (IsSpawned) networkInfiniteStamina.Value = enabled;
        else offlineInfiniteStamina = enabled;
        if (enabled) SetStamina(MaxStamina);
    }
    private bool offlineSprintExhausted, localSprintIntent;
    private double staminaRegenAt;
    public float MaxStamina => Mathf.Max(1f, maxStamina);
    public float CurrentStamina => IsSpawned ? networkStamina.Value : offlineStamina;
    public float NormalizedStamina => Mathf.Clamp01(CurrentStamina / MaxStamina);
    private bool SprintExhausted => IsSpawned ? networkSprintExhausted.Value : offlineSprintExhausted;
    public bool CanSprintWithStamina => (health == null || !health.IsDead) &&
        !SprintExhausted && (sprintStaminaPerSecond <= 0f || CurrentStamina > 0f);

    public void ReportSprintIntent(bool active)
    {
        if (!(Offline || (IsSpawned && IsOwner))) return;
        localSprintIntent = active;
        if (IsSpawned && networkSprintIntent.Value != active)
            networkSprintIntent.Value = active;
    }

    private void SetStamina(float value)
    {
        value = Mathf.Clamp(value, 0f, MaxStamina);
        if (IsSpawned) networkStamina.Value = value;
        else offlineStamina = value;
        bool exhausted = SprintExhausted;
        if (value <= 0f) exhausted = true;
        else if (value >= Mathf.Min(MaxStamina, Mathf.Max(1f, sprintResumeStamina))) exhausted = false;
        if (IsSpawned) networkSprintExhausted.Value = exhausted;
        else offlineSprintExhausted = exhausted;
    }

    private bool TrySpendStamina(float amount)
    {
        if (!(Offline || (IsSpawned && IsServer))) return false;
        if (InfiniteStamina) return true;
        if (CurrentStamina < amount) return false;
        if (amount <= 0f) return true;
        SetStamina(CurrentStamina - amount);
        staminaRegenAt = CombatClock + staminaRegenDelay;
        return true;
    }

    private bool TryPayAttack(Phase next)
    {
        float cost = next == Phase.Heavy || next == Phase.HeavyRepeat || next == Phase.QuickHeavy
            ? heavyStaminaCost : next == Phase.Light3 ? finalLightStaminaCost : lightStaminaCost;
        return TrySpendStamina(cost * SwordMultiplier(SwordStat.AttackStamina));
    }

    private void UpdateStamina()
    {
        if (InfiniteStamina) { SetStamina(MaxStamina); return; }
        if (health != null && health.IsDead) return;
        bool sprintIntent = IsSpawned && !IsOwner ? networkSprintIntent.Value : localSprintIntent;
        bool sprinting = sprintIntent && !InCombat && !LockedCombatStance &&
            !MovementCommitted && CanStart() && CanSprintWithStamina;
        if (sprinting && sprintStaminaPerSecond > 0f)
        {
            SetStamina(CurrentStamina - sprintStaminaPerSecond * Time.deltaTime);
            staminaRegenAt = CombatClock + staminaRegenDelay;
            return;
        }
        // No regeneration during a committed swing, quickdraw or dodge.
        if (IsStrikePhase || IsDodging || Current == Phase.QuickLight || Current == Phase.QuickHeavy)
            return;
        if (CombatClock >= staminaRegenAt && CurrentStamina < MaxStamina)
            SetStamina(CurrentStamina + staminaRegenPerSecond * Time.deltaTime);
    }

    [Header("Defense")]
    [SerializeField, Range(0.05f, 0.3f)] private float parryWindowSeconds = 0.22f;
    [SerializeField, Range(0.1f, 1f)] private float parryRearmSeconds = 0.28f;
    [SerializeField, Range(45f, 180f)] private float defenseArcDegrees = 120f;
    [SerializeField, Range(0f, 1f)] private float blockDamageReduction = 1f;
    [SerializeField, Range(0.1f, 1f)] private float guardMovementMultiplier = 0.6f;
    [SerializeField] private AudioClip blockClashOverride, parryClashOverride;
    private AudioClip defaultBlockClash, defaultParryClash;
    private double pendingParryUntil;
    [Header("Evasion")]
    [SerializeField, Min(0f)] private float rollEntryBlendSeconds = 0.15f;
    [SerializeField, Min(0f)] private float rollCancelBlendSeconds = 0.12f;
    [SerializeField, Min(0.1f)] private float quickstepDistance = 1.5f;
    [SerializeField, Min(0.1f)] private float extendedDodgeRollDistance = 4f;
    [SerializeField, Range(0.05f, 0.5f)] private float dodgeBufferSeconds = 0.25f;
    private readonly NetworkVariable<Vector3> networkDodgeDirection = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Vector3 offlineDodgeDirection;
    private readonly NetworkVariable<uint> networkDodgeSequence = new NetworkVariable<uint>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private uint offlineDodgeSequence, presentedDodgeSequence, motionDodgeSequence;
    private uint DodgeSequence => IsSpawned ? networkDodgeSequence.Value : offlineDodgeSequence;
    private float DodgeCancelFrame => IsDodgeRoll ? 20f : 12f;
    private bool DodgeCancelable => IsDodging &&
        ((Offline || (IsSpawned && IsServer)) ? PhaseFrame : attackPresentationElapsed * 30f) >= DodgeCancelFrame;
    private bool DodgeWeaponReady => WeaponDrawn && Current != Phase.Stowing;
    private byte bufferedDodge;
    private Vector3 bufferedDodgeDirection;
    private double bufferedDodgeExpires;
    private bool dodgeReturnRelaxed;
    private InputAction dodgeStepAction, dodgeRollAction;
    private static bool IsDodgePhase(Phase phase) => phase >= Phase.DodgeForward && phase <= Phase.DodgeRollForwardLeft;
    public bool IsDodging => IsDodgePhase(Current);
    private bool IsDodgeRoll => Current >= Phase.DodgeRollForward && IsDodging;
    public bool DodgeInvulnerable => (Offline || (IsSpawned && IsServer)) && IsDodging &&
        (health == null || !health.IsPostureBroken) &&
        (IsDodgeRoll ? PhaseFrame >= 5f && PhaseFrame < 18f : PhaseFrame >= 3f && PhaseFrame < 11f);
    private Vector3 DodgeWorldDirection => IsSpawned ? networkDodgeDirection.Value : offlineDodgeDirection;
    private static float DodgeDuration(Phase phase)
    {
        int i = (int)phase - (int)Phase.DodgeForward;
        if (i < 0 || i >= 16) return 0f;
        if (i < 8) return 17f / 30f;
        return (i == 8 || i == 9 || i == 15 ? 24f : 25f) / 30f;
    }
    private bool CanInterruptForDodge()
    {
        if (IsDodging) return DodgeCancelable;
        if (Current == Phase.BlockIdle || Current == Phase.BlockEnter) return true;
        return CanInterruptForDefense();
    }
    private AudioSource defenseAudio;
    private double nextParryAllowedAt;
    private bool guardHeld, previousGuard;
    private bool attackOverridesGuard;
    // Authority-only combo memory while the player briefly returns to held guard.
    private const float GuardComboContinuationSeconds = 0.7f;
    private Phase guardComboNext = Phase.Light;
    private double guardComboUntil;
    private bool CanAttackFromDefense => Current == Phase.BlockEnter || Current == Phase.BlockIdle ||
        Current == Phase.BlockExit || Current == Phase.BlockReaction || Current == Phase.ParryReaction;
    public bool GuardMovementActive => Current == Phase.Parry || Current == Phase.BlockEnter ||
        Current == Phase.BlockIdle || Current == Phase.BlockReaction || Current == Phase.ParryReaction;
    public float GuardMovementMultiplier => GuardMovementActive ? guardMovementMultiplier : 1f;
    public float BlockDamageMultiplier => 1f - blockDamageReduction;
    private static bool IsDefense(Phase phase) =>
        phase == Phase.Parry || phase == Phase.BlockEnter || phase == Phase.BlockIdle ||
        phase == Phase.BlockExit || phase == Phase.BlockReaction || phase == Phase.ParryReaction;

    private bool CanInterruptForDefense()
    {
        if (IsDodging) return DodgeCancelable;
        if (!IsBusy || Current == Phase.ExitCombat || Current == Phase.BlockExit) return true;
        switch (Current)
        {
            case Phase.Light: return PhaseFrame < 5f || PhaseFrame >= 15f;
            case Phase.Light2: return PhaseFrame < 3f || PhaseFrame >= 11f;
            case Phase.Light3: return PhaseFrame < 5f || PhaseFrame >= 16f;
            case Phase.Heavy:
            case Phase.HeavyRepeat: return PhaseFrame < 12f || PhaseFrame >= 41f;
            case Phase.Recovery:
            case Phase.Recovery2: return true;
            default: return false;
        }
    }
    // This method is called only by the authoritative melee damage resolver.
    public CombatDefenseResult ResolveIncomingMelee(Transform attackerRoot, float incomingDamage, Vector3 point, Vector3 incoming)
    {
        if (!(Offline || (IsSpawned && IsServer)) || attackerRoot == null ||
            health == null || health.IsDead) return CombatDefenseResult.None;
        if (DodgeInvulnerable) return CombatDefenseResult.Dodge;
        if (health.IsPostureBroken || !WeaponDrawn) return CombatDefenseResult.None;
        Vector3 toward = attackerRoot.position - transform.position;
        toward.y = 0f;
        Vector3 forward = transform.forward;
        forward.y = 0f;
        if (toward.sqrMagnitude < 0.0001f || forward.sqrMagnitude < 0.0001f ||
            Vector3.Dot(toward.normalized, forward.normalized) <
            Mathf.Cos(defenseArcDegrees * 0.5f * Mathf.Deg2Rad)) return CombatDefenseResult.None;
        if (Current == Phase.Parry && TryConfirmDeflection(CombatClock))
            return CombatDefenseResult.Parry;
        if (Current == Phase.BlockEnter || Current == Phase.BlockIdle ||
            (guardHeld && (Current == Phase.BlockReaction || Current == Phase.ParryReaction)))
        {
            float cost = Mathf.Clamp(incomingDamage * blockStaminaDamageScale, 6f, 30f);
            if (!TrySpendStamina(cost))
            {
                // An unaffordable block fails completely and breaks guard.
                SetStamina(0f);
                staminaRegenAt = CombatClock + staminaRegenDelay;
                health.ForcePostureBreak();
                return CombatDefenseResult.None;
            }
            RecordBlock(point, incoming);
            SetPhase(Phase.BlockReaction);
            EmitDefenseFeedback(false);
            return CombatDefenseResult.Block;
        }
        return CombatDefenseResult.None;
    }
    private bool TryConfirmDeflection(double contactTime)
    {
        if (health == null || health.IsDead || health.IsPostureBroken ||
            contactTime < parryOpenedAt || contactTime > parryClosedAt ||
            !TrySpendStamina(parryStaminaCost)) return false;
        parryClosedAt = -100;
        SetPhase(Phase.ParryReaction);
        nextParryAllowedAt = CombatClock;
        EmitDefenseFeedback(true);
        return true;
    }

    private bool FacingContact(Transform attacker)
    {
        Vector3 delta = Vector3.ProjectOnPlane(attacker.position - transform.position, Vector3.up);
        return delta.sqrMagnitude > 0.0001f &&
            Vector3.Dot(delta.normalized, Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized)
            >= Mathf.Cos(defenseArcDegrees * 0.5f * Mathf.Deg2Rad);
    }

    private static AudioClip MakeClash(bool parry, bool critical = false)
    {
        const int sampleRate = 24000;
        int length = Mathf.RoundToInt(sampleRate * (parry ? 0.16f : 0.21f));
        float[] data = new float[length];
        uint rng = parry ? 0x43c671u : 0x1b98f3u;
        float fundamental = critical ? 185f : parry ? 920f : 410f;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / sampleRate;
            rng = unchecked(rng * 1664525u + 1013904223u);
            float hiss = ((rng >> 8) / 16777215f) * 2f - 1f;
            float metal = Mathf.Sin(2f * Mathf.PI * fundamental * t) * 0.40f +
                Mathf.Sin(2f * Mathf.PI * fundamental * 1.53f * t) * 0.28f +
                Mathf.Sin(2f * Mathf.PI * fundamental * 2.19f * t) * 0.20f;
            float envelope = Mathf.Min(1f, t * 700f) * Mathf.Exp(-t * (parry ? 26f : 20f));
            if (critical) metal = .6f * metal + .7f * Mathf.Sin(2f * Mathf.PI * (115f - 200f * t) * t);
            data[i] = (metal + hiss * Mathf.Exp(-t * 85f) * 0.35f) *
                envelope * (parry ? 0.45f : 0.36f);
        }
        AudioClip clip = AudioClip.Create(critical ? "DNU Critical" : parry ? "DNU Parry Clash" : "DNU Block Clash",
            length, 1, sampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }
    private void PresentDefenseFeedback(bool parry, bool critical = false)
    {
        impactLocalStart = Time.unscaledTime;
        impactStrength = parry ? 0.9f : 0.25f;
        if (Application.isBatchMode) return;
        AudioClip clip = parry ? parryClashOverride : blockClashOverride;
        if (clip == null)
        {
            if (parry)
                clip = defaultParryClash != null ? defaultParryClash : (defaultParryClash = MakeClash(true));
            else
                clip = defaultBlockClash != null ? defaultBlockClash : (defaultBlockClash = MakeClash(false));
        }
        if (defenseAudio == null)
        {
            defenseAudio = GetComponent<AudioSource>();
            if (defenseAudio == null) defenseAudio = gameObject.AddComponent<AudioSource>();
            defenseAudio.playOnAwake = false;
            defenseAudio.spatialBlend = 0.8f;
            defenseAudio.minDistance = 1.5f;
            defenseAudio.maxDistance = 18f;
        }
        if (critical)
            clip = criticalSound != null ? criticalSound : (criticalSound = MakeClash(false, true));
        defenseAudio.PlayOneShot(clip, critical ? 1.15f : 1f);
    }
    private void EmitDefenseFeedback(bool parry)
    {
        if (IsSpawned) DefenseFeedbackRpc(parry);
        else PresentDefenseFeedback(parry);
    }
    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void DefenseFeedbackRpc(bool parry) => PresentDefenseFeedback(parry);

    private void BeginDefensiveHitstop(float seconds)
    {
        hitstopIssued = true;
        double until = CombatClock + seconds;
        if (IsSpawned) networkHitstopUntil.Value = System.Math.Max(networkHitstopUntil.Value, until);
        else offlineHitstopUntil = System.Math.Max(offlineHitstopUntil, until);
    }
    public void ReceiveParryRebound(Vector3 direction)
    {
        if (!(Offline || (IsSpawned && IsServer))) return;
        parried = IsStrikePhase || Current == Phase.Recovery || Current == Phase.Recovery2;
        BeginDefensiveHitstop(0.11f);
        if (health != null) health.ReceiveImpact(direction, 0.7f);
        Vector3 point = transform.position + Vector3.up * 1.3f;
        if (IsSpawned) ImpactPresentationRpc(point, direction, 0.7f);
        else PresentImpact(point, direction, 0.7f);
    }

    [Header("Weapon Hit Detection")]
    [SerializeField, Min(0.001f)] private float bladeRadius = 0.025f;
    [SerializeField] private bool overrideBladeSegment;
    [SerializeField] private Vector3 bladeBaseLocal, bladeTipLocal;
    private bool bladeReady, previousBladeValid;
    private int diagnosticSamples, diagnosticOverlaps, diagnosticHits, diagnosticRejected;
    internal bool diagnosticsVisible, showBlade, showBoxes, showWindow, showRiposte, showParry, hideTrail;
    private float nextDiagnosticSync;
    private float remoteDiagnosticFrame;
    private bool remoteDiagnosticActive, remoteBladeReady;
    private Vector3 remoteBladeBase, remoteBladeTip;
    private bool remoteBladeValid;
    private float remoteDiagnosticReceivedAt = -1f;
    private string diagnosticLast = "No hit yet";
    private float diagnosticDamageTime;
    private Vector3 diagnosticDamagePoint;
    private float diagnosticDamage;
    private Vector3 previousGrip;
    private Quaternion previousSwordRotation;
    [SerializeField, Min(0f)] private float contactMargin = 0.025f;
    private float ContactRadius => Mathf.Max(0.005f, bladeRadius + contactMargin);
    private readonly RaycastHit[] obstructionHits = new RaycastHit[32];
    private float previousBladeFrame;
    private int previousBladePhase = -1;
    private int hurtboxMask;
    private readonly Collider[] bladeHits = new Collider[64];
    [SerializeField, Min(0f)] private float closeStrikeReach = 1.15f;
    [SerializeField, Range(0f, 90f)] private float closeStrikeHalfAngle = 65f;
    private int diagnosticAssistHits;
    private readonly Collider[] assistHits = new Collider[64];
    private readonly HashSet<Transform> swingTargets = new HashSet<Transform>();
    private readonly Dictionary<Transform, CombatHurtbox> sampleTargets = new Dictionary<Transform, CombatHurtbox>();
    private float remaining;
    private readonly NetworkVariable<double> networkHitstopUntil = new NetworkVariable<double>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private double offlineHitstopUntil;
    private double CombatClock => IsSpawned ? NetworkManager.ServerTime.Time : Time.unscaledTimeAsDouble;
    private bool HitstopActive => CombatClock < (IsSpawned ? networkHitstopUntil.Value : offlineHitstopUntil);
    private float attackPlaybackRate = 1f;
    private float impactLocalStart = -100f;
    private float impactStrength;
    private TrailRenderer strikeTrail;
    private Material strikeMaterial;
    public float CameraImpact => impactStrength * Mathf.Pow(1f - Mathf.Clamp01((Time.unscaledTime - impactLocalStart) / 0.18f), 2f);
    private float ImpactRate
    {
        get
        {
            double left = (IsSpawned ? networkHitstopUntil.Value : offlineHitstopUntil) - CombatClock;
            float duration = (Current == Phase.Light ? 0.085f : Current == Phase.Light2 ? 0.075f : Current == Phase.Light3 ? 0.115f : 0.155f) *
                SwordMultiplier(Current == Phase.Heavy || Current == Phase.HeavyRepeat ? SwordStat.HeavyHitstop : SwordStat.LightHitstop);
            if (left <= 0) return 1f;
            float t = Mathf.Clamp01(1f - (float)left / duration);
            if (t < 0.12f) return Mathf.Lerp(1f, 0.035f, Mathf.SmoothStep(0f, 1f, t / 0.12f));
            if (t < 0.72f) return 0.035f;
            return Mathf.Lerp(0.035f, 1f, Mathf.SmoothStep(0f, 1f, (t - 0.72f) / 0.28f));
        }
    }
    private float CombinedImpactRate => ProtectedDefenseAction ? 1f : Mathf.Min(ImpactRate, health != null ? health.ReceivedImpactRate : 1f);

    private void PresentImpact(Vector3 point, Vector3 direction, float strength)
    {
        impactLocalStart = Time.unscaledTime;
        impactStrength = strength;
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ImpactPresentationRpc(Vector3 point, Vector3 direction, float strength)
    {
        PresentImpact(point, direction, strength);
    }

    private void UpdateStrikeTrail(bool inHand)
    {
        if (Application.isBatchMode || !bladeReady) return;
        if (strikeTrail == null)
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) return;
            GameObject tip = new GameObject("Strike trail");
            tip.transform.SetParent(sword, false);
            tip.transform.localPosition = bladeTipLocal;
            strikeTrail = tip.AddComponent<TrailRenderer>();
            strikeMaterial = new Material(shader);
            strikeTrail.sharedMaterial = strikeMaterial;
            strikeTrail.time = 0.085f; strikeTrail.minVertexDistance = 0.025f;
            strikeTrail.startWidth = 0.055f; strikeTrail.endWidth = 0f;
            strikeTrail.startColor = new Color(0.9f, 0.95f, 1f, 0.35f);
            strikeTrail.endColor = new Color(0.9f, 0.95f, 1f, 0f);
            strikeTrail.emitting = false;
        }
        AnimatorStateInfo state = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
        float frames = Current == Phase.Light ? 19f : Current == Phase.Light2 ? 15f : Current == Phase.Light3 ? 39f : 72f;
        float frame = state.normalizedTime * frames;
        strikeTrail.emitting = !hideTrail && inHand && state.fullPathHash == expectedAttackState && GetHitWindow(out float start, out float end, out _) && frame >= start - 2f && frame < end + 2f && CombinedImpactRate > 0.2f;
    }

    public override void OnDestroy()
    {
        if (strikeMaterial != null) Destroy(strikeMaterial);
        if (defaultBlockClash != null) Destroy(defaultBlockClash);
        if (defaultParryClash != null) Destroy(defaultParryClash);
        if (criticalSound != null) Destroy(criticalSound);
        base.OnDestroy();
    }

    private void OnDisable()
    {
        ReleaseRiposte();
        lastLight = -10;
        blockedPending = showingBrokenIdle = parried = showingFatigue = wasPaired = shownRecovery = false;
        if (animator != null) animator.speed = 1f;
        if (strikeTrail != null) { strikeTrail.emitting = false; strikeTrail.Clear(); }
        CancelTurn();
        bufferedDodge = 0;
    }

    // Owner drives yaw, matching the existing owner-controlled movement path.
    private readonly NetworkVariable<int> networkTurn = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private int localTurn, presentedTurn;
    private float turnElapsed, turnStartYaw, turnYawDelta;
    private bool turnLockedFacing, presentedLockStance;
    private bool LockedCombatStance => presentation != null && presentation.LockedCombatStance;
    private bool CanTurn => (Current == Phase.Ready || Current == Phase.Relaxed) &&
        (health == null || (!health.IsDead && !health.IsPostureBroken));
    private int TurnCode => IsSpawned && !IsOwner ? networkTurn.Value : localTurn;
    private void SetTurn(int code)
    {
        localTurn = code;
        if (IsSpawned && IsOwner) networkTurn.Value = code;
    }
    public void CancelTurn()
    {
        if (localTurn != 0) SetTurn(0);
    }
    private static int TurnAngle(int code) => Mathf.Abs(code) % 1000;
    private static float TurnDuration(int angle) => (angle == 45 ? 13f : angle == 90 ? 17f : 29f) / 30f;
    private static int TurnHash(int code)
    {
        bool relaxed = Mathf.Abs(code) >= 1000;
        return Animator.StringToHash("Base Layer." + (relaxed ? "ShortswordHandling.Relaxed" : "ShortswordCombat.Combat") +
            "Turn" + (code < 0 ? "Left" : "Right") + TurnAngle(code));
    }
    private void PresentTurn()
    {
        if (animator == null) return;
        int code = CanTurn ? TurnCode : 0;
        bool locked = LockedCombatStance;
        bool lockStanceChanged = locked != presentedLockStance;
        presentedLockStance = locked;
        int idleState = Current == Phase.Ready || locked ? ReadyState : RelaxedState;

        if (code == presentedTurn)
        {
            // A lock toggle with an otherwise unchanged Relaxed phase still
            // needs an explicit locomotion handoff after a combat turn.
            if (code == 0 && CanTurn && !showingFatigue && Current == Phase.Relaxed && lockStanceChanged)
                BlendLocomotion(idleState, 0.12f);
            return;
        }
        presentedTurn = code;
        if (code != 0)
            animator.CrossFadeInFixedTime(TurnHash(code), 0.08f, 0, 0f);
        else if (CanTurn)
            animator.CrossFadeInFixedTime(idleState, 0.12f, 0, 0f);
    }
    // Returns true while stationary facing is handled by authored turns.
    public bool UpdateStationaryTurn(Vector3 forward, bool eligible, float dt, bool lockedFacing = false)
    {
        if (!eligible || !CanTurn || animator == null || forward.sqrMagnitude < 0.01f)
        {
            CancelTurn();
            PresentTurn();
            return false;
        }
        // Changing between camera facing and target facing invalidates the
        // original yaw objective. Finish cancellation before selecting a new turn.
        if (localTurn != 0 && turnLockedFacing != lockedFacing)
        {
            CancelTurn();
            PresentTurn();
            return true;
        }
        if (localTurn == 0)
        {
            float delta = Mathf.DeltaAngle(transform.eulerAngles.y, Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg);
            float abs = Mathf.Abs(delta);
            // Lock-on uses the combat turn set, including its small 45-degree
            // steps, even if the underlying weapon phase is currently Relaxed.
            bool relaxed = Current == Phase.Relaxed && !lockedFacing;
            float deadZone = lockedFacing ? 15f : relaxed ? 65f : 32f;
            if (abs < deadZone) return true;
            int angle = lockedFacing ? (abs >= 135f ? 180 : abs >= 67.5f ? 90 : 45) :
                (abs >= 150f ? 180 : abs >= 70f || relaxed ? 90 : 45);
            int code = (angle + (relaxed ? 1000 : 0)) * (delta < 0f ? -1 : 1);
            if (!animator.HasState(0, TurnHash(code))) return false;
            turnStartYaw = transform.eulerAngles.y;
            // Use the same authored turn curve, scaled to the actual target
            // angle. This avoids overshooting and then sliding or counter-turning.
            turnYawDelta = lockedFacing ? delta : Mathf.Sign(code) * angle;
            turnLockedFacing = lockedFacing;
            turnElapsed = 0f;
            SetTurn(code);
            PresentTurn();
            return true;
        }
        int degrees = TurnAngle(localTurn);
        turnElapsed += dt * CombinedImpactRate;
        float frame = turnElapsed * 30f;
        float amount = degrees == 180
            ? 90f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, 14f, frame)) + 90f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(14f, 28f, frame))
            : degrees * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, degrees == 45 ? 12f : 16f, frame));
        transform.rotation = Quaternion.Euler(0f, turnStartYaw + turnYawDelta * (amount / degrees), 0f);
        if (turnElapsed >= TurnDuration(degrees))
        {
            SetTurn(0);
            PresentTurn();
        }
        return true;
    }

    // Release builds use the unchanged baseline; developer equipment is compiled out.
    private enum SwordStat : byte
    {
        LightDamage, HeavyDamage, AttackSpeed, RecoveryDuration, AttackStamina,
        PostureDamage, LightHitstop, HeavyHitstop, CameraImpact, RiposteDamage
    }
    private float SwordMultiplier(SwordStat stat)
    {
#if UNITY_EDITOR || DEBUG
        SwordDefinition def = Equipment;
        if (def != null)
        {
            switch (stat)
            {
                case SwordStat.LightDamage: return def.lightDamageMultiplier;
                case SwordStat.HeavyDamage: return def.heavyDamageMultiplier;
                case SwordStat.AttackSpeed: return def.attackSpeedMultiplier;
                case SwordStat.RecoveryDuration: return def.recoveryDurationMultiplier;
                case SwordStat.AttackStamina: return def.attackStaminaMultiplier;
                case SwordStat.PostureDamage: return def.postureDamageMultiplier;
                case SwordStat.LightHitstop: return def.lightHitstopMultiplier;
                case SwordStat.HeavyHitstop: return def.heavyHitstopMultiplier;
                case SwordStat.CameraImpact: return def.cameraImpactMultiplier;
                case SwordStat.RiposteDamage: return def.riposteDamageMultiplier;
            }
        }
#endif
        return 1f;
    }
    // The gameplay phase clock and Animator advance together in authored 30 FPS frames.
    private float PhaseSpeedMultiplier =>
        IsStrikePhase ? SwordMultiplier(SwordStat.AttackSpeed) :
        Current == Phase.Recovery || Current == Phase.Recovery2 ?
            1f / SwordMultiplier(SwordStat.RecoveryDuration) : 1f;
    private float PostureDamageForStrike(float actualDamage)
    {
        float damageScale = SwordMultiplier(Current == Phase.Heavy || Current == Phase.HeavyRepeat
            ? SwordStat.HeavyDamage : SwordStat.LightDamage);
        return actualDamage / damageScale * SwordMultiplier(SwordStat.PostureDamage);
    }

    private bool hitstopIssued;
    private bool IsStrikePhase => Current == Phase.Light || Current == Phase.Light2 || Current == Phase.Light3 || Current == Phase.Heavy || Current == Phase.HeavyRepeat;

    private float StrikeRate(float frame)
    {
        switch (Current)
        {
            case Phase.Light: return frame < 7f ? 0.9f : frame < 15f ? 1.25f : 1.1f;
            case Phase.Light2: return frame < 4f ? 1f : frame < 11f ? 1.35f : 1.1f;
            case Phase.Light3: return frame < 8f ? 0.8f : frame < 16f ? 1.4f : 1.15f;
            case Phase.Heavy:
            case Phase.HeavyRepeat: return frame < 24f ? 1.05f : frame < 30f ? 0.65f : frame < 41f ? 1.6f : 1.2f;
            default: return 1f;
        }
    }

    private void BeginStrikeHitstop()
    {
        if (hitstopIssued) return;
        hitstopIssued = true;
        float duration = (Current == Phase.Light ? 0.085f : Current == Phase.Light2 ? 0.075f : Current == Phase.Light3 ? 0.115f : 0.155f) *
            SwordMultiplier(Current == Phase.Heavy || Current == Phase.HeavyRepeat ? SwordStat.HeavyHitstop : SwordStat.LightHitstop);
        if (IsSpawned) networkHitstopUntil.Value = CombatClock + duration;
        else offlineHitstopUntil = CombatClock + duration;
    }
    private float phaseDuration;
    private byte queuedAttack;
    private bool CanBufferAttack => Current == Phase.BlockedRecoil || Current == Phase.Light || Current == Phase.Light2 ||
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

    private bool IsGuardBrokenPhase => Current == Phase.GuardBreak || Current == Phase.GuardBreakUnarmed;
    private static bool IsReactionPhase(Phase phase) => phase >= Phase.HitReactionFront && phase <= Phase.DeathBack;
    private CombatReaction CurrentReaction => IsReactionPhase(Current) ?
        (CombatReaction)((int)Current - (int)Phase.HitReactionFront + 1) : CombatReaction.None;
    private CombatReaction pendingDamageReaction;
    private double reactionResistUntil;
    private readonly NetworkVariable<bool> networkReactionWeaponInHand = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private bool offlineReactionWeaponInHand;
    private bool ReactionWeaponInHand => IsSpawned ? networkReactionWeaponInHand.Value : offlineReactionWeaponInHand;
    public bool ReactionActive => IsReactionPhase(Current) || pendingDamageReaction != CombatReaction.None;
    public bool GroundReactionActive => CombatHealth.IsGroundReaction(CurrentReaction) ||
        CombatHealth.IsGroundReaction(pendingDamageReaction);

    // Resolve after the hit's sweep has finished iterating; no reaction can
    // mutate another player's active sweep collections inside the resolver.
    public void QueueDamageReaction(CombatReaction reaction)
    {
        if (!(Offline || (IsSpawned && IsServer)) || reaction == CombatReaction.None) return;
        if (CombatHealth.IsDeathReaction(reaction))
        {
            if (!CombatHealth.IsDeathReaction(CurrentReaction)) pendingDamageReaction = reaction;
            return;
        }
        if (health == null || health.IsDead || GroundReactionActive) return;
        if (ProtectedDefenseAction) return;
        bool knockdown = CombatHealth.IsGroundReaction(reaction);
        // Knockdown is a heavy follow-up to an already broken guard.
        if (!knockdown && (ReactionActive || IsGuardBrokenPhase || health.IsPostureBroken || CombatClock < reactionResistUntil)) return;
        // A committed heavy strike withstands light flinches, but still takes damage.
        if (CombatHealth.IsLightReaction(reaction) &&
            (Current == Phase.Heavy || Current == Phase.HeavyRepeat) && PhaseFrame >= 12f && PhaseFrame < 41f) return;
        // Nonlethal full-body reactions are authored for grounded standing characters.
        if (!(knockdown && health.IsPostureBroken) &&
            (IsSpawned && !IsOwner ? presentation == null || !presentation.CanStartRemoteCombat :
            movement == null || !movement.IsPhysicallyGrounded ||
            movement.CurrentPosture != PlayerMovement.PostureState.Standing)) return;
        pendingDamageReaction = reaction;
    }

    private void BeginDamageReaction(CombatReaction reaction)
    {
        bool inHand = IsReactionPhase(Current) ? ReactionWeaponInHand :
            sword != null && handSocket != null ? sword.parent == handSocket : WeaponDrawn;
        if (IsSpawned) networkReactionWeaponInHand.Value = inHand;
        else offlineReactionWeaponInHand = inHand;
        pendingDamageReaction = CombatReaction.None;
        pendingParryUntil = 0;
        bufferedDodge = 0;
        guardComboUntil = 0;
        attackOverridesGuard = false;
        CancelTurn();
        if (CombatHealth.IsDeathReaction(reaction)) guardHeld = false;
        if (CombatHealth.IsGroundReaction(reaction) && health != null) health.CompletePostureBreak("follow-up knockdown");
        SetPhase((Phase)((int)Phase.HitReactionFront + (int)reaction - 1));
    }

    private bool ProtectedDefenseAction => IsDodging || Current == Phase.Parry || Current == Phase.ParryReaction;

    private bool AdvanceDamageReaction()
    {
        if (health != null && health.IsDead)
        {
            // The fatal hit already applied damage. Keep its queued death until pair release.
            if (IsGuardBrokenPhase && Paired && health.RiposteVictimActive) return true;
            if (!CombatHealth.IsDeathReaction(CurrentReaction))
                BeginDamageReaction(CombatHealth.IsDeathReaction(pendingDamageReaction) ? pendingDamageReaction : CombatReaction.DeathFront);
            return true;
        }
        if (CombatHealth.IsDeathReaction(CurrentReaction))
        {
            BeginDamageReaction(CurrentReaction == CombatReaction.DeathBack ? CombatReaction.GetUpBack : CombatReaction.GetUpFront);
            return true;
        }
        if (ProtectedDefenseAction) pendingDamageReaction = CombatReaction.None;
        if (pendingDamageReaction != CombatReaction.None)
        {
            CombatReaction reaction = pendingDamageReaction;
            pendingDamageReaction = CombatReaction.None;
            if (!CombatHealth.IsDeathReaction(reaction) && (CombatHealth.IsGroundReaction(reaction) || health == null || !health.IsPostureBroken))
            {
                BeginDamageReaction(reaction);
                return true;
            }
        }
        if (!IsReactionPhase(Current)) return false;
        // Guard breaks outrank light/heavy flinches, but never interrupt a fall/get-up.
        if (health != null && health.IsPostureBroken && !GroundReactionActive) return false;
        remaining -= Time.deltaTime * CombinedImpactRate;
        if (remaining > 0f) return true;
        if (CurrentReaction == CombatReaction.KnockdownFront || CurrentReaction == CombatReaction.KnockdownBack)
        {
            BeginDamageReaction(CurrentReaction == CombatReaction.KnockdownBack ? CombatReaction.GetUpBack : CombatReaction.GetUpFront);
            return true;
        }
        reactionResistUntil = CombatClock + 0.65;
        SetPhase(ReactionWeaponInHand ? (guardHeld ? Phase.BlockEnter : Phase.Ready) : Phase.Stowed);
        return true;
    }

    public bool WeaponDrawn => IsReactionPhase(Current) ? ReactionWeaponInHand : Current != Phase.Stowed && Current != Phase.Drawing &&
        Current != Phase.QuickLight && Current != Phase.QuickHeavy && Current != Phase.GuardQuickDraw &&
        Current != Phase.GuardBreakUnarmed;
    public bool MovementCommitted => IsBusy && Current != Phase.Drawing && Current != Phase.Stowing && Current != Phase.ExitCombat &&
        Current != Phase.Parry && Current != Phase.BlockEnter && Current != Phase.BlockIdle && Current != Phase.BlockExit;
    public float AttackTurnSpeed
    {
        get
        {
            if (HitstopActive) return 0f;
            float frame = attackPresentationElapsed * 30f;
            switch (Current)
            {
                case Phase.QuickLight:
                case Phase.QuickHeavy:
                case Phase.Recovery:
                case Phase.Recovery2: return 720f;
                case Phase.Light: return frame < 10f ? 720f : frame < 15f ? 120f : 360f;
                case Phase.Light2: return frame < 6f ? 720f : frame < 11f ? 120f : 360f;
                case Phase.Light3: return frame < 10f ? 720f : frame < 16f ? 120f : frame < 26f ? 360f : 720f;
                case Phase.Heavy:
                case Phase.HeavyRepeat: return frame < 35f ? 540f : frame < 41f ? 60f : frame < 55f ? 240f : 720f;
                default: return 0f;
            }
        }
    }
    private bool Handling => Current == Phase.Drawing || Current == Phase.Stowing || Current == Phase.ExitCombat;
    private int handlingLayer = -1;
    private float attackPresentationElapsed;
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
        Current == Phase.Recovery || Current == Phase.Recovery2 || Current == Phase.Light2 || Current == Phase.Light3 ||
        IsDefense(Current) || IsDodging || Current == Phase.GuardBreak || PerformingRiposte || Current == Phase.ParriedRecoil;

    private void Awake()
    {
        offlineStamina = MaxStamina;
        input = GetComponent<PlayerInput>();
        movement = GetComponent<PlayerMovement>();
        presentation = GetComponent<PlayerAnimation>();
        health = GetComponent<CombatHealth>();
        animator = GetComponentInChildren<Animator>(true);
        if (animator != null)
        {
            handlingLayer = animator.GetLayerIndex("Weapon Handling");
        }
        hurtboxMask = LayerMask.GetMask("Hurtbox");
        bladeReady = ConfigureBlade();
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
#if UNITY_EDITOR || DEBUG
        BeginEquipmentSync();
#endif
        remoteBladeValid = false;
        remoteDiagnosticReceivedAt = -1f;
        pendingDamageReaction = CombatReaction.None;
        reactionResistUntil = 0;
        if (IsServer) networkReactionWeaponInHand.Value = false;
        presented = -1;
        inputReady = false;
        previousGuard = false;
        bufferedDodge = 0;
        localSprintIntent = false;
        if (IsOwner) networkSprintIntent.Value = false;
        if (IsServer)
        {
            networkDodgeDirection.Value = Vector3.zero;
            networkInfiniteStamina.Value = false;
            networkSprintExhausted.Value = false;
            SetStamina(MaxStamina);
            staminaRegenAt = 0;
            guardHeld = false;
            nextParryAllowedAt = 0;
            if (animator != null) animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            SetPhase(Phase.Stowed);
        }
    }

    public override void OnNetworkDespawn()
    {
#if UNITY_EDITOR || DEBUG
        EndEquipmentSync();
#endif
        ReleaseRiposte();
        lastLight = -10;
        blockedPending = showingBrokenIdle = parried = showingFatigue = wasPaired = shownRecovery = false;
        predictedParryUntil = 0;
        parryOpenedAt = parryClosedAt = requestedParryTime = -100;
        pendingContacts.Clear();
        parryDiagnostic = "No input";
        remoteBladeValid = false;
        remoteDiagnosticReceivedAt = -1f;
        pendingDamageReaction = CombatReaction.None;
        reactionResistUntil = 0;
        offlineReactionWeaponInHand = false;
        offlinePhase = Phase.Stowed;
        offlineStamina = MaxStamina;
        offlineInfiniteStamina = false;
        offlineSprintExhausted = localSprintIntent = false;
        staminaRegenAt = 0;
        localTurn = presentedTurn = 0;
        presentedLockStance = false;
        presented = -1;
        inputReady = false;
        charging = false;
        guardHeld = false;
        previousGuard = false;
        guardComboUntil = 0;
        pendingParryUntil = 0;
        bufferedDodge = 0;
        offlineDodgeDirection = Vector3.zero;
        nextParryAllowedAt = 0;
        offlineHitstopUntil = 0;
        if (animator != null) animator.speed = 1f;
        ResetBladeSweep();
    }

    private bool Offline => !IsSpawned &&
        (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening);

    private void Update()
    {
        attackPlaybackRate = CombinedImpactRate * PhaseSpeedMultiplier * StrikeRate(attackPresentationElapsed * 30f);
        if (Offline || (IsSpawned && IsServer))
        {
            UpdateStamina();
            FlushPendingContacts();
            AdvancePhase();
        }

        if (Offline || (IsSpawned && IsOwner))
            ReadInput();
        else
        {
            inputReady = false;
            charging = false;
        }

        if (!CanTurn && localTurn != 0) CancelTurn();
        if (Current == Phase.Parry || Current == Phase.ParryReaction ||
            ReactionActive || IsGuardBrokenPhase || PerformingRiposte || Current == Phase.ParriedRecoil)
            predictedParryUntil = 0;
        if (IsSpawned && IsOwner && !IsServer &&
            Time.unscaledTimeAsDouble < predictedParryUntil && animator != null && handlingLayer >= 0)
        {
            if (presented != (int)Phase.Parry)
            {
                presented = (int)Phase.Parry;
                FadeHandling(1f, 0.045f);
                BlendLocomotion(ReadyState, 0.09f);
                animator.CrossFadeInFixedTime(Animator.StringToHash("Weapon Handling.Parry"),
                    0.035f, handlingLayer, 0f);
            }
        }
        else PresentPhase();
        PresentTurn();
        attackPlaybackRate = CombinedImpactRate * PhaseSpeedMultiplier * StrikeRate(attackPresentationElapsed * 30f);
        if (animator != null) animator.speed = attackPlaybackRate;
        PolishPresentation();
        attackPresentationElapsed += Time.deltaTime * attackPlaybackRate;
        if (handlingLayer >= 0)
        {
            handlingFadeElapsed += Time.deltaTime;
            float t = Mathf.Clamp01(handlingFadeElapsed / handlingFadeDuration);
            handlingWeight = Mathf.Lerp(handlingFadeFrom, handlingFadeTo, Mathf.SmoothStep(0f, 1f, t));
            animator.SetLayerWeight(handlingLayer, handlingWeight);
        }
    }

    private void LateUpdate()
    {
        if (hipSeat == null || sword == null || handSocket == null || animator == null)
            return;
        bool inHand;
        switch (Current)
        {
            case Phase.Stowed:
            case Phase.GuardBreakUnarmed: inHand = false; break;
            case Phase.Drawing: inHand = ReachedTransfer(DrawState, 10f / 24f); break;
            case Phase.QuickLight:
            case Phase.GuardQuickDraw:
            case Phase.QuickHeavy: inHand = ReachedTransfer(QuickState, 5f / 11f); break;
            case Phase.Stowing: inHand = !ReachedTransfer(StowState, 15f / 24f); break;
            default: inHand = true; break;
        }
        if (IsReactionPhase(Current)) inHand = ReactionWeaponInHand;
        AttachSword(inHand ? handSocket : hipSeat);
        UpdateStrikeTrail(inHand);
        if (Offline || (IsSpawned && IsServer))
            EvaluateBlade(inHand);
        if ((Application.isEditor || Debug.isDebugBuild) && IsSpawned && IsServer && !IsOwner &&
            Time.unscaledTime >= nextDiagnosticSync)
        {
            nextDiagnosticSync = Time.unscaledTime + 0.1f;
            bool valid = bladeReady && sword != null;
            DiagnosticSnapshotRpc(PhaseFrame, DiagnosticWindowActive, bladeReady, valid,
                valid ? sword.TransformPoint(bladeBaseLocal) : Vector3.zero,
                valid ? sword.TransformPoint(bladeTipLocal) : Vector3.zero,
                diagnosticSamples, diagnosticOverlaps, diagnosticHits, diagnosticRejected, diagnosticOutsideHits, diagnosticBlocked, diagnosticAnimatorFrame, diagnosticAssistHits, RiposteDebug());
        }
    }

    private bool ConfigureBlade()
    {
        if (sword == null || hurtboxMask == 0)
        {
            Debug.LogWarning("[Combat] Missing sword or Hurtbox layer.", this);
            return false;
        }
        if (overrideBladeSegment)
            return (bladeTipLocal - bladeBaseLocal).sqrMagnitude > 0.0001f;

        // Fit the segment in sword-local coordinates, not world AABB coordinates.
        MeshFilter[] meshes = sword.GetComponentsInChildren<MeshFilter>(true);
        bool namedBlade = false;
        foreach (MeshFilter mesh in meshes)
            if (mesh.sharedMesh != null && (mesh.name.ToLowerInvariant().Contains("blade") ||
                mesh.sharedMesh.name.ToLowerInvariant().Contains("blade"))) namedBlade = true;
        Bounds bounds = default;
        bool found = false;
        foreach (MeshFilter mesh in meshes)
        {
            if (mesh.sharedMesh == null) continue;
            if (namedBlade && !mesh.name.ToLowerInvariant().Contains("blade") &&
                !mesh.sharedMesh.name.ToLowerInvariant().Contains("blade")) continue;
            Bounds local = mesh.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = local.center + Vector3.Scale(local.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 point = sword.InverseTransformPoint(mesh.transform.TransformPoint(corner));
                if (!found) { bounds = new Bounds(point, Vector3.zero); found = true; }
                else bounds.Encapsulate(point);
            }
        }
        if (!found) { Debug.LogWarning("[Combat] No sword mesh for blade calibration.", this); return false; }
        int axis = bounds.size.y > bounds.size.x ? 1 : 0;
        if (bounds.size.z > bounds.size[axis]) axis = 2;
        Vector3 a = bounds.center, b = bounds.center;
        a[axis] = bounds.min[axis]; b[axis] = bounds.max[axis];
        // Sword origin is the calibrated grip; the farther endpoint is the tip.
        if (a.sqrMagnitude > b.sqrMagnitude) { Vector3 temp = a; a = b; b = temp; }
        bladeBaseLocal = namedBlade ? a : Vector3.Lerp(a, b, 0.15f);
        bladeTipLocal = b;
        return (bladeTipLocal - bladeBaseLocal).sqrMagnitude > 0.0001f;
    }

    private void ResetBladeSweep()
    {
        previousBladeValid = false;
        previousBladePhase = -1;
        swingTargets.Clear();
    }

    private bool animationStrikeActive;
    private int expectedAttackState;
    private int diagnosticOutsideHits, diagnosticBlocked;
    private float diagnosticAnimatorFrame;
    private bool DiagnosticWindowActive => animationStrikeActive;

    private bool GetHitWindow(out float start, out float end, out float damage)
    {
        switch (Current)
        {
            case Phase.Light: start = 10; end = 15; damage = 20 * SwordMultiplier(SwordStat.LightDamage); return true;
            case Phase.Light2: start = 6; end = 11; damage = 20 * SwordMultiplier(SwordStat.LightDamage); return true;
            case Phase.Light3: start = 10; end = 16; damage = 30 * SwordMultiplier(SwordStat.LightDamage); return true;
            case Phase.Heavy:
            case Phase.HeavyRepeat: start = 35; end = 41; damage = 45 * SwordMultiplier(SwordStat.HeavyDamage); return true;
            default: start = end = damage = 0; return false;
        }
    }

    private void EvaluateBlade(bool inHand)
    {
        animationStrikeActive = false;
        if (blockedPending) return;
        if (CombinedImpactRate < 0.1f) return;
        if (!bladeReady || !inHand || (health != null && (health.IsDead || health.IsPostureBroken)) ||
            !GetHitWindow(out float start, out float end, out float damage))
        {
            previousBladeValid = false;
            return;
        }
        Vector3 a = sword.TransformPoint(bladeBaseLocal);
        Vector3 b = sword.TransformPoint(bladeTipLocal);
        Vector3 grip = sword.position;
        Quaternion rotation = sword.rotation;
        AnimatorStateInfo state = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
        if (state.fullPathHash != expectedAttackState || expectedAttackState == 0)
        {
            previousBladeValid = false;
            return;
        }
        float authoredFrames = Current == Phase.Light ? 19f : Current == Phase.Light2 ? 15f : Current == Phase.Light3 ? 39f : 72f;
        float frame = state.normalizedTime * authoredFrames;
        diagnosticAnimatorFrame = frame;
        animationStrikeActive = frame >= start && frame < end;
        bool same = previousBladeValid && previousBladePhase == (int)Current && frame >= previousBladeFrame;
        if (same && frame > previousBladeFrame && previousBladeFrame < end && frame >= start)
        {
            float from = Mathf.Clamp01((start - previousBladeFrame) / (frame - previousBladeFrame));
            float to = Mathf.Clamp01((end - previousBladeFrame) / (frame - previousBladeFrame));
            float translation = Vector3.Distance(previousGrip, grip);
            float angle = Quaternion.Angle(previousSwordRotation, rotation) * Mathf.Deg2Rad;
            float reach = Mathf.Max(Vector3.Distance(a, grip), Vector3.Distance(b, grip));
            float travel = translation + angle * reach;
            if (translation <= 2f && travel <= 5f)
            {
                Physics.SyncTransforms();
                int steps = Mathf.Clamp(Mathf.CeilToInt(travel * (to - from) / ContactRadius), 1, 256);
                Vector3 localA = Quaternion.Inverse(rotation) * (a - grip);
                Vector3 localB = Quaternion.Inverse(rotation) * (b - grip);
                for (int i = 0; i <= steps; i++)
                {
                    float t = Mathf.Lerp(from, to, (float)i / steps);
                    Vector3 g = Vector3.Lerp(previousGrip, grip, t);
                    Quaternion q = Quaternion.Slerp(previousSwordRotation, rotation, t);
                    SampleBlade(g + q * localA, g + q * localB, damage, g);
                }
            }
        }
        else if (animationStrikeActive)
        {
            Physics.SyncTransforms();
            SampleBlade(a, b, damage, grip);
        }
        // Run after the physical sweep, and only during or across the authored strike interval.
        float assistImpact = Current == Phase.Light ? 13f : Current == Phase.Light2 ? 8f : Current == Phase.Light3 ? 12f : 38f;
        if ((animationStrikeActive && frame >= assistImpact) ||
            (same && previousBladeFrame < end && frame >= assistImpact && frame > previousBladeFrame))
            SampleCloseStrike(damage);
        previousGrip = grip;
        previousSwordRotation = rotation;
        previousBladeFrame = frame;
        previousBladePhase = (int)Current;
        previousBladeValid = true;
    }

    private void SampleBlade(Vector3 a, Vector3 b, float damage, Vector3 grip)
    {
        diagnosticSamples++;
        // Include the short grip-to-blade gap for point-blank contact, never extend beyond the tip.
        Vector3 contactBase = Vector3.Distance(grip, a) <= 0.30f ? grip : a;
        int count = Physics.OverlapCapsuleNonAlloc(contactBase, b, ContactRadius, bladeHits, hurtboxMask, QueryTriggerInteraction.Collide);
        Collider[] hits = bladeHits;
        if (count == bladeHits.Length)
        {
            hits = Physics.OverlapCapsule(contactBase, b, ContactRadius, hurtboxMask, QueryTriggerInteraction.Collide);
            count = hits.Length;
        }
        diagnosticOverlaps += count;
        sampleTargets.Clear();
        for (int i = 0; i < count; i++)
        {
            CombatHurtbox box = hits[i].GetComponent<CombatHurtbox>();
            if (box == null || !box.isActiveAndEnabled || box.DamageMultiplier <= 0f) continue;
            Transform target = box.CharacterRoot;
            if (target == null || target == transform || target.IsChildOf(transform) ||
                transform.IsChildOf(target) || swingTargets.Contains(target)) continue;
            if (BlockedByEnvironment(grip, box.HurtboxCollider.ClosestPoint(grip), target))
            {
                diagnosticBlocked++;
                continue;
            }
            // Stable region selection for simultaneous overlaps: highest multiplier, then enum order.
            if (!sampleTargets.TryGetValue(target, out CombatHurtbox prior) ||
                box.DamageMultiplier > prior.DamageMultiplier ||
                (box.DamageMultiplier == prior.DamageMultiplier && (int)box.BodyRegion < (int)prior.BodyRegion))
                sampleTargets[target] = box;
        }
        ResolveSampleTargets(damage, false);
    }

    private void SampleCloseStrike(float damage)
    {
        if (closeStrikeReach <= 0f) return;
        Physics.SyncTransforms();
        CharacterController controller = GetComponent<CharacterController>();
        Vector3 center = controller != null ? transform.TransformPoint(controller.center) : transform.position;
        float height = controller != null ? controller.height * Mathf.Abs(transform.lossyScale.y) : 2f;
        Vector3 lower = center - Vector3.up * height * 0.22f;
        Vector3 upper = center + Vector3.up * height * 0.22f;
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        float minDot = Mathf.Cos(closeStrikeHalfAngle * Mathf.Deg2Rad);
        int count = Physics.OverlapCapsuleNonAlloc(lower, upper, closeStrikeReach, assistHits, hurtboxMask, QueryTriggerInteraction.Collide);
        Collider[] hits = assistHits;
        if (count == assistHits.Length)
        {
            hits = Physics.OverlapCapsule(lower, upper, closeStrikeReach, hurtboxMask, QueryTriggerInteraction.Collide);
            count = hits.Length;
        }
        sampleTargets.Clear();
        for (int i = 0; i < count; i++)
        {
            CombatHurtbox box = hits[i].GetComponent<CombatHurtbox>();
            if (box == null || !box.isActiveAndEnabled || box.DamageMultiplier <= 0f) continue;
            Transform target = box.CharacterRoot;
            if (target == null || target == transform || target.IsChildOf(transform) ||
                transform.IsChildOf(target) || swingTargets.Contains(target)) continue;
            Vector3 direction = Vector3.ProjectOnPlane(target.position - transform.position, Vector3.up);
            if (direction.sqrMagnitude < 0.0001f || Vector3.Dot(forward, direction.normalized) < minDot) continue;
            // Prefer central anatomical contact, never manufacture a headshot from assistance.
            if (box.BodyRegion != CombatBodyRegion.Chest && box.BodyRegion != CombatBodyRegion.Abdomen &&
                box.BodyRegion != CombatBodyRegion.Pelvis) continue;
            Vector3 contact = box.HurtboxCollider.ClosestPoint(center);
            Vector3 planar = Vector3.ProjectOnPlane(contact - center, Vector3.up);
            if (planar.sqrMagnitude > closeStrikeReach * closeStrikeReach ||
                Mathf.Abs(contact.y - center.y) > height * 0.45f) continue;
            if (BlockedByEnvironment(center, contact, target)) { diagnosticBlocked++; continue; }
            if (!sampleTargets.TryGetValue(target, out CombatHurtbox prior) ||
                (contact - center).sqrMagnitude < (prior.HurtboxCollider.ClosestPoint(center) - center).sqrMagnitude)
                sampleTargets[target] = box;
        }
        ResolveSampleTargets(damage, true);
    }

    private void ResolveSampleTargets(float damage, bool assisted)
    {
        foreach (var entry in sampleTargets)
        {
            if (blockedPending || (health != null && health.IsPostureBroken)) break;
            if (swingTargets.Contains(entry.Key)) continue;
            swingTargets.Add(entry.Key);
            var contact = new PendingContact
            {
                Hurtbox = entry.Value, Damage = damage, PostureDamage = PostureDamageForStrike(damage), Assisted = assisted,
                Time = CombatClock, Due = CombatClock + ContactGrace,
                Point = entry.Value.HurtboxCollider.ClosestPoint(sword.position),
                Incoming = previousBladeValid && (sword.TransformPoint(bladeTipLocal) - (previousGrip + previousSwordRotation * bladeTipLocal)).sqrMagnitude > .00001f
                    ? (sword.TransformPoint(bladeTipLocal) - (previousGrip + previousSwordRotation * bladeTipLocal)).normalized
                    : (entry.Key.position - transform.position).normalized,
                Direction = (entry.Key.position - transform.position).normalized,
                Strength = Current == Phase.Heavy || Current == Phase.HeavyRepeat ? 1f : Current == Phase.Light3 ? 0.7f : 0.45f
            };
            PlayerCombat defender = entry.Key.GetComponent<PlayerCombat>();
            // Only unresolved frontal contacts against remote defenders wait.
            if (defender != null && defender.CanDeferContact && defender.FacingContact(transform) &&
                !defender.IsDodging && !IsDefense(defender.Current))
                pendingContacts.Add(contact);
            else ResolveContact(contact, false);
        }
    }

    private void FlushPendingContacts()
    {
        for (int i = 0; i < pendingContacts.Count;)
        {
            PendingContact contact = pendingContacts[i];
            if (contact.Hurtbox == null || contact.Hurtbox.CharacterRoot == null)
            {
                pendingContacts.RemoveAt(i);
                continue;
            }
            PlayerCombat defender = contact.Hurtbox.CharacterRoot.GetComponent<PlayerCombat>();
            bool valid = defender != null && defender.parryOpenedAt <= contact.Time &&
                defender.parryClosedAt >= contact.Time;
            if (!valid && CombatClock < contact.Due) { i++; continue; }
            pendingContacts.RemoveAt(i);
            if (valid && defender.TryConfirmDeflection(contact.Time))
            {
                if (health != null) health.AddPosturePressure(contact.PostureDamage * 1.5f);
                ReceiveParryRebound(-contact.Direction);
                diagnosticHits++;
                diagnosticLast = "Compensated parry";
            }
            else ResolveContact(contact, true);
        }
    }

    private void ResolveContact(PendingContact contact, bool historicalMiss)
    {
        if (contact.Hurtbox == null || contact.Hurtbox.CharacterRoot == null) return;
        Transform target = contact.Hurtbox.CharacterRoot;
        if (!CombatDamageResolver.TryResolveMeleeHit(contact.Hurtbox, transform, contact.Damage,
            out float applied, out CombatDefenseResult defense, historicalMiss, contact.Point, contact.Incoming, contact.PostureDamage))
        {
            diagnosticRejected++;
            return;
        }
        if (defense == CombatDefenseResult.Dodge) { diagnosticLast = "Evaded " + target.name; return; }
        if (defense == CombatDefenseResult.Parry) ReceiveParryRebound(-contact.Direction);
        else if (defense == CombatDefenseResult.Block)
        {
            BeginDefensiveHitstop(0.06f);
            // Defer phase changes until the sweep has finished enumerating contacts.
            if (IsStrikePhase) blockedPending = true;
        }
        else BeginStrikeHitstop();
        if (applied > 0f)
        {
            CombatHealth victim = target.GetComponent<CombatHealth>();
            if (victim != null) victim.ReceiveImpact(contact.Direction, contact.Strength);
            float visualStrength = contact.Strength * SwordMultiplier(SwordStat.CameraImpact);
            if (IsSpawned) ImpactPresentationRpc(contact.Point, contact.Direction, visualStrength);
            else PresentImpact(contact.Point, contact.Direction, visualStrength);
        }
        diagnosticHits++;
        if (contact.Assisted) diagnosticAssistHits++;
        if (!AttackActive && !historicalMiss) diagnosticOutsideHits++;
        diagnosticLast = $"{target.name}: {defense}, {applied:F2} damage";
        diagnosticDamage = applied;
        diagnosticDamageTime = Time.unscaledTime;
        diagnosticDamagePoint = contact.Point;
        if ((Application.isEditor || Debug.isDebugBuild) && IsSpawned && IsServer && !IsOwner)
            DiagnosticHitRpc(contact.Point, applied, (int)contact.Hurtbox.BodyRegion);
    }

    private bool BlockedByEnvironment(Vector3 origin, Vector3 contact, Transform target)
    {
        Vector3 delta = contact - origin;
        float distance = delta.magnitude;
        if (distance <= 0.001f) return false;
        int count = Physics.RaycastNonAlloc(origin, delta / distance, obstructionHits, distance,
            ~hurtboxMask, QueryTriggerInteraction.Ignore);
        RaycastHit[] hits = obstructionHits;
        if (count == obstructionHits.Length)
        {
            hits = Physics.RaycastAll(origin, delta / distance, distance, ~hurtboxMask, QueryTriggerInteraction.Ignore);
            count = hits.Length;
        }
        for (int i = 0; i < count; i++)
        {
            Transform obstacle = hits[i].collider.transform;
            if (obstacle == transform || obstacle.IsChildOf(transform) ||
                obstacle == target || obstacle.IsChildOf(target)) continue;
            return true;
        }
        return false;
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void DiagnosticSnapshotRpc(float frame, bool active, bool ready, bool valid, Vector3 a, Vector3 b,
        int samples, int overlaps, int hits, int rejected, int outsideHits, int blocked, float animatorFrame, int assistCount, string riposte)
    {
        remoteRiposte = riposte;
        remoteDiagnosticReceivedAt = Time.unscaledTime;
        remoteDiagnosticFrame = frame;
        remoteDiagnosticActive = active;
        remoteBladeReady = ready;
        remoteBladeValid = valid;
        remoteBladeBase = a;
        remoteBladeTip = b;
        diagnosticSamples = samples;
        diagnosticOverlaps = overlaps;
        diagnosticHits = hits;
        diagnosticRejected = rejected;
        diagnosticOutsideHits = outsideHits;
        diagnosticBlocked = blocked;
        diagnosticAnimatorFrame = animatorFrame;
        diagnosticAssistHits = assistCount;
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void DiagnosticHitRpc(Vector3 point, float damage, int region)
    {
        diagnosticDamagePoint = point;
        diagnosticDamage = damage;
        diagnosticDamageTime = Time.unscaledTime;
        diagnosticLast = $"{(CombatBodyRegion)region}: {damage:F2} damage";
    }

    private CombatHealth[] diagnosticTargets;
    private CombatHurtbox[] diagnosticBoxes;
    private float refreshBoxes;
    private CombatHurtbox[] DiagnosticBoxes()
    {
        if (diagnosticBoxes == null || Time.unscaledTime >= refreshBoxes)
        {
            refreshBoxes = Time.unscaledTime + 1;
            diagnosticTargets = FindObjectsByType<CombatHealth>();
            diagnosticBoxes = FindObjectsByType<CombatHurtbox>();
        }
        return diagnosticBoxes;
    }

    private void OnGUI()
    {
        if (!(Offline || (IsSpawned && IsOwner))) return;
        Camera cam = input != null ? input.camera : null;
        if (cam == null || !cam.isActiveAndEnabled) return;
        Rect viewport = cam.pixelRect;
        GUI.BeginGroup(new Rect(viewport.x, Screen.height - viewport.yMax, viewport.width, viewport.height));
#if UNITY_EDITOR || DEBUG
        MotionOverlay(cam);
#endif
        DrawStaminaMeter(viewport);
        DrawPostureMeter(viewport);
        if ((!Application.isEditor && !Debug.isDebugBuild) || !(diagnosticsVisible || showBlade || showBoxes || showWindow || showRiposte || showParry))
        {
            GUI.EndGroup();
            return;
        }
        bool remote = IsSpawned && !IsServer;
        bool active = remote ? remoteDiagnosticActive : DiagnosticWindowActive;
        if (diagnosticsVisible || showWindow || showRiposte || showParry)
        {
        GUILayout.BeginArea(new Rect(12, 12, Mathf.Max(1, Mathf.Min(420, viewport.width - 24)), remote ? 456 : 416), GUI.skin.box);
        GUILayout.Label("DNU — ANIMATION STRIKE DIAGNOSTICS");
        GUILayout.Label($"Authority: {(Offline ? "Offline" : IsServer ? "Server" : "Client")} | Blade: {(remote ? remoteBladeReady : bladeReady)} | Mask: {hurtboxMask}");
        if (remote)
        {
            GUILayout.Label("Green: live local blade | Orange: server snapshot");
            GUILayout.Label(remoteDiagnosticReceivedAt < 0f ? "Server snapshot: waiting" :
                $"Server snapshot received {(Time.unscaledTime - remoteDiagnosticReceivedAt) * 1000f:F0} ms ago");
        }
        GUILayout.Label($"Phase: {Current} | {(remote ? "Server " : "")}Frame: {(remote ? remoteDiagnosticFrame : PhaseFrame):F1} | Active: {active}");
        GUILayout.Label($"Samples: {diagnosticSamples} | Overlaps: {diagnosticOverlaps} | Hits: {diagnosticHits} | Rejected: {diagnosticRejected}");
        GUILayout.Label($"Sword: {(sword != null ? sword.name : "Missing")} | Hand: {(sword != null && sword.parent == handSocket)} | Seat: {hipSeat != null}");
        GUILayout.Label($"Animator frame: {diagnosticAnimatorFrame:F1} | Timer mismatch hits: {diagnosticOutsideHits}");
        GUILayout.Label($"Obstruction rejects: {diagnosticBlocked} | Assisted hits: {diagnosticAssistHits}");
        GUILayout.Label(diagnosticLast);
        if (showRiposte) GUILayout.Label(remote ? remoteRiposte : RiposteDebug());
        if (showParry) GUILayout.Label("Parry: " + parryDiagnostic);
        if (health != null)
        {
            GUILayout.Label($"HP: {health.CurrentHealth:F1}/{health.MaxHealth:F0} | Test: {health.DebugHealthMode}");
        }
        GUILayout.EndArea();
        }
        // Draw the unmodified server sample first, then the live local pose on top.
        // These are diagnostic overlays only; EvaluateBlade remains server-authoritative.
        if (showBlade && remote && remoteBladeValid)
            DrawDiagnosticBlade(cam, remoteBladeBase, remoteBladeTip, new Color(1f, 0.55f, 0.12f));
        if ((showBlade || showWindow && active) && bladeReady && sword != null)
            DrawDiagnosticBlade(cam, sword.TransformPoint(bladeBaseLocal), sword.TransformPoint(bladeTipLocal),
                remote ? Color.green : active ? Color.red : Color.green);
        if (showBoxes) foreach (CombatHurtbox box in DiagnosticBoxes())
        {
            if (box == null || box.CharacterRoot == transform || box.HurtboxCollider == null || !box.HurtboxCollider.enabled) continue;
            Bounds bounds = box.HurtboxCollider.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 a = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((i & (1 << axis)) != 0) continue;
                    Vector3 b = a; b[axis] += bounds.size[axis];
                    DrawDiagnosticLine(cam, a, b, Color.cyan);
                }
            }
        }
        if (showBoxes) foreach (CombatHealth target in diagnosticTargets)
        {
            if (target == null || target == health) continue;
            Vector3 screen = cam.WorldToScreenPoint(target.transform.position + Vector3.up * 1.5f);
            if (screen.z <= 0 || !cam.pixelRect.Contains(new Vector2(screen.x, screen.y))) continue;
            screen.x -= viewport.x;
            float y = viewport.yMax - screen.y;
            GUI.Box(new Rect(screen.x - 65, y - 23, 130, 23), $"{target.CurrentHealth:F1} / {target.MaxHealth:F0}");
            Color old = GUI.color;
            GUI.color = Color.red;
            GUI.DrawTexture(new Rect(screen.x - 60, y, 120, 7), Texture2D.whiteTexture);
            GUI.color = Color.green;
            GUI.DrawTexture(new Rect(screen.x - 60, y, 120 * target.NormalizedHealth, 7), Texture2D.whiteTexture);
            GUI.color = new Color(0.15f, 0.13f, 0.10f, 0.9f);
            GUI.DrawTexture(new Rect(screen.x - 60, y + 10, 120, 6), Texture2D.whiteTexture);
            GUI.color = target.IsPostureBroken ? new Color(1f, 0.35f, 0.12f) : new Color(0.9f, 0.64f, 0.18f);
            GUI.DrawTexture(new Rect(screen.x - 60, y + 10, 120 * target.NormalizedPosture, 6), Texture2D.whiteTexture);
            GUI.color = old;
            if (target.IsPostureBroken)
                GUI.Box(new Rect(screen.x - 65, y + 19, 130, 22), "POSTURE BROKEN");
        }
        float age = Time.unscaledTime - diagnosticDamageTime;
        if (diagnosticDamage > 0 && age < 1.2f)
        {
            Vector3 screen = cam.WorldToScreenPoint(diagnosticDamagePoint + Vector3.up * age * 0.5f);
            if (screen.z > 0) GUI.Label(new Rect(screen.x - viewport.x - 30, viewport.yMax - screen.y, 100, 30), $"-{diagnosticDamage:F1}");
        }
        GUI.EndGroup();
    }

    // Temporary HUD for balance testing, clipped independently to each camera.
    private void DrawStaminaMeter(Rect viewport)
    {
        float width = Mathf.Min(220f, viewport.width - 24f);
        if (width <= 0f || viewport.height < 50f) return;
        float left = (viewport.width - width) * 0.5f;
        float top = viewport.height - 42f;
        Color oldColor = GUI.color;
        GUI.color = new Color(0.08f, 0.09f, 0.08f, 0.85f);
        GUI.DrawTexture(new Rect(left, top + 20f, width, 9f), Texture2D.whiteTexture);
        GUI.color = SprintExhausted ? new Color(0.83f, 0.55f, 0.24f) : new Color(0.30f, 0.72f, 0.39f);
        GUI.DrawTexture(new Rect(left, top + 20f, width * NormalizedStamina, 9f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        GUI.Label(new Rect(left, top, width, 20f), $"Stamina {CurrentStamina:F0} / {MaxStamina:F0}");
        GUI.color = oldColor;
    }

    private void DrawPostureMeter(Rect viewport)
    {
        if (health == null || viewport.height < 84f) return;
        float width = Mathf.Min(220f, viewport.width - 24f);
        if (width <= 0f) return;
        float left = (viewport.width - width) * 0.5f;
        float top = viewport.height - 76f;
        Color oldColor = GUI.color;
        GUI.color = new Color(0.15f, 0.13f, 0.10f, 0.9f);
        GUI.DrawTexture(new Rect(left, top + 20f, width, 9f), Texture2D.whiteTexture);
        GUI.color = health.IsPostureBroken ? new Color(1f, 0.35f, 0.12f) : new Color(0.9f, 0.64f, 0.18f);
        GUI.DrawTexture(new Rect(left, top + 20f, width * health.NormalizedPosture, 9f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        GUI.Label(new Rect(left, top, width, 20f), health.IsPostureBroken ? "POSTURE BROKEN" :
            $"Posture {health.PosturePressure:F0} / {health.MaxPosture:F0}");
        GUI.color = oldColor;
    }

    private void DrawDiagnosticBlade(Camera cam, Vector3 a, Vector3 b, Color color)
    {
        Vector3 axis = (b - a).normalized;
        Vector3 u = Vector3.Cross(axis, Vector3.up).normalized;
        if (u.sqrMagnitude < 0.01f) u = Vector3.Cross(axis, Vector3.right).normalized;
        Vector3 v = Vector3.Cross(axis, u);
        DrawDiagnosticLine(cam, a, b, color);
        for (int i = 0; i < 12; i++)
        {
            float t = i * Mathf.PI * 2f / 12f, n = (i + 1) * Mathf.PI * 2f / 12f;
            Vector3 x = (u * Mathf.Cos(t) + v * Mathf.Sin(t)) * ContactRadius;
            Vector3 y = (u * Mathf.Cos(n) + v * Mathf.Sin(n)) * ContactRadius;
            DrawDiagnosticLine(cam, a + x, a + y, color);
            DrawDiagnosticLine(cam, b + x, b + y, color);
            if (i % 3 == 0) DrawDiagnosticLine(cam, a + x, b + x, color);
        }
    }

    private static void DrawDiagnosticLine(Camera cam, Vector3 a, Vector3 b, Color color)
    {
        Vector3 x = cam.WorldToScreenPoint(a), y = cam.WorldToScreenPoint(b);
        if (x.z <= 0 || y.z <= 0) return;
        Vector2 start = new Vector2(x.x - cam.pixelRect.x, cam.pixelRect.yMax - x.y), end = new Vector2(y.x - cam.pixelRect.x, cam.pixelRect.yMax - y.y);
        Vector2 delta = end - start;
        Matrix4x4 oldMatrix = GUI.matrix;
        Color oldColor = GUI.color;
        GUI.color = color;
        GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, start);
        GUI.DrawTexture(new Rect(start.x, start.y, delta.magnitude, 2), Texture2D.whiteTexture);
        GUI.matrix = oldMatrix;
        GUI.color = oldColor;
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
#if UNITY_EDITOR || DEBUG
        if (activeDefinition != null) { FitWeapon(seat); return; }
#endif
        sword.localPosition = Vector3.zero;
        sword.localRotation = Quaternion.identity;
        sword.localScale = Vector3.one;
    }

    private bool CanStart()
    {
        if (Paired || ReactionActive || IsGuardBrokenPhase || (health != null && (health.IsDead || health.IsPostureBroken)))
            return false;
        if (IsSpawned && !IsOwner)
            return presentation != null && presentation.CanStartRemoteCombat;
        return movement.enabled && movement.IsPhysicallyGrounded &&
            movement.CurrentPosture == PlayerMovement.PostureState.Standing &&
            !movement.IsRecoveringFromHardLanding;
    }

    private double predictedParryUntil;
    private double parryOpenedAt = -100, parryClosedAt = -100;
    private double requestedParryTime = -100;
    private const double ContactGrace = 0.15;
    private struct PendingContact
    {
        public CombatHurtbox Hurtbox;
        public float Damage, PostureDamage, Strength;
        public bool Assisted;
        public double Time, Due;
        public Vector3 Point, Direction, Incoming;
    }
    private readonly List<PendingContact> pendingContacts = new();
    private bool CanDeferContact => IsSpawned && !IsOwner && WeaponDrawn &&
        health != null && !health.IsDead && !health.IsPostureBroken &&
        CanBeginParryFromPhase() && CanStart();

    private uint parryRequestSequence;
    private string parryDiagnostic = "No input";

    private void PressParry()
    {
        if (Offline || IsServer)
        {
            Accept(3);
            parryDiagnostic = Current == Phase.Parry ? "Accepted locally" : "Rejected: " + Current;
            return;
        }
        if (!IsSpawned || !IsOwner) return;
        parryDiagnostic = "Awaiting server";
        if (WeaponDrawn && CanStart() && CanBeginParryFromPhase() &&
            CurrentStamina >= parryStaminaCost)
            predictedParryUntil = Time.unscaledTimeAsDouble + parryWindowSeconds;
        RequestParryRpc(++parryRequestSequence, NetworkManager.ServerTime.Time);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestParryRpc(uint sequence, double observedServerTime)
    {
        double age = CombatClock - observedServerTime;
        // Client clock is a bounded hint, never an unrestricted rewind.
        requestedParryTime = double.IsNaN(age) || double.IsInfinity(age) ? CombatClock :
            System.Math.Max(CombatClock - ContactGrace, System.Math.Min(CombatClock, observedServerTime));
        Accept(3);
        requestedParryTime = -100;
        ParryAcknowledgedRpc(sequence, Current == Phase.Parry, (byte)Current,
            (float)(age * 1000.0));
    }

    [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
    private void ParryAcknowledgedRpc(uint sequence, bool accepted, byte phase, float ageMs)
    {
        if (sequence != parryRequestSequence) return;
        parryDiagnostic = $"{(accepted ? "Accepted" : "Rejected")} | {(Phase)phase} | clock offset {ageMs:F0} ms";
        if (!accepted) predictedParryUntil = 0;
    }

    private void ReadInput()
    {
        if (!input.isActiveAndEnabled || !input.inputIsActive ||
            input.currentActionMap == null || input.currentActionMap.name != "Gameplay")
        {
            if (inputReady && previousGuard) Request(4);
                previousGuard = false;
            inputReady = false;
            charging = false;
            return;
        }

        // Only paired devices: no Keyboard.current / Gamepad.current.
        bool attack = false;
        bool draw = false;
        bool guard = false;
        bool guardPressed = false, guardReleased = false;
        foreach (InputDevice device in input.devices)
        {
            if (device is Keyboard keyboard)
                draw |= keyboard.rKey.isPressed;
            else if (device is Mouse mouse && Cursor.lockState == CursorLockMode.Locked)
            {
                attack |= mouse.leftButton.isPressed;
                guard |= mouse.rightButton.isPressed;
                guardPressed |= mouse.rightButton.wasPressedThisFrame;
                guardReleased |= mouse.rightButton.wasReleasedThisFrame;
            }
            else if (device is Gamepad pad)
            {
                draw |= pad.dpad.up.isPressed;
                attack |= pad.rightTrigger.isPressed;
                guard |= pad.rightShoulder.isPressed;
                guardPressed |= pad.rightShoulder.wasPressedThisFrame;
                guardReleased |= pad.rightShoulder.wasReleasedThisFrame;
            }
        }

        if (!inputReady)
        {
            previousAttack = attack;
            previousDraw = draw;
            previousGuard = guard;
                inputReady = true;
            return;
        }

        // Press opens the deflection window immediately; release only ends held guard.
        if (guardPressed || (guard && !previousGuard)) PressParry();
        if (!guard && (guardReleased || previousGuard)) Request(4);
        if (dodgeStepAction == null) dodgeStepAction = input.actions.FindAction("Gameplay/Crouch", false);
        if (dodgeRollAction == null) dodgeRollAction = input.actions.FindAction("Gameplay/Jump", false);
        bool rollPressed = dodgeRollAction != null && dodgeRollAction.WasPressedThisFrame();
        bool stepPressed = dodgeStepAction != null && dodgeStepAction.WasPressedThisFrame();
        bool dodgePressed = WeaponDrawn && (rollPressed || stepPressed);
        if (dodgePressed)
        {
            charging = false;
            RequestDodge(rollPressed, movement.GetCameraRelativeDodgeDirection());
        }
        if (!dodgePressed &&
            (!IsBusy || CanBufferAttack || DodgeCancelable || CanAttackFromDefense || Current == Phase.Parry) && CanStart())
        {
            if (!guard && !IsBusy && draw && !previousDraw)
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
        previousGuard = guard;
    }

    private void Request(byte action)
    {
        bool locked = action == 1 && movement.IsLockedOn;
        CombatHealth target = locked ? movement.CombatTarget : null;
        if (Offline || (IsSpawned && IsServer))
            Accept(action, target, locked);
        else if (IsSpawned && IsOwner)
            RequestCombatRpc(action, locked, target != null && target.IsSpawned ? target.NetworkObjectId : ulong.MaxValue);
    }

    private void RequestDodge(bool roll, Vector3 direction)
    {
        if (!DodgeWeaponReady || !CanStart()) return;
        if (Offline || (IsSpawned && IsServer)) AcceptDodge(roll, direction);
        else if (IsSpawned && IsOwner) RequestDodgeRpc(roll, direction);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestDodgeRpc(bool roll, Vector3 direction) => AcceptDodge(roll, direction);

    private void AcceptDodge(bool roll, Vector3 direction)
    {
        if (!DodgeWeaponReady || !CanStart() ||
            float.IsNaN(direction.x) || float.IsNaN(direction.y) || float.IsNaN(direction.z) ||
            float.IsInfinity(direction.x) || float.IsInfinity(direction.y) || float.IsInfinity(direction.z))
            return;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.5f || direction.sqrMagnitude > 1.5f) return;
        direction.Normalize();
        if (CanInterruptForDodge()) StartDodge(roll, direction);
        else if (IsDodging || IsStrikePhase || Current == Phase.Recovery || Current == Phase.Recovery2)
        {
            bufferedDodge = (byte)(roll ? 2 : 1);
            bufferedDodgeDirection = direction;
            bufferedDodgeExpires = CombatClock + (IsDodging ? 0.20 : dodgeBufferSeconds);
        }
    }

    private bool StartDodge(bool roll, Vector3 direction)
    {
        if (!TrySpendStamina(roll ? rollStaminaCost : quickstepStaminaCost))
        {
            bufferedDodge = 0;
            return false;
        }
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < 0.001f) forward = Vector3.forward;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        float radians = Mathf.Atan2(Vector3.Dot(direction, right), Vector3.Dot(direction, forward));
        int octant = (Mathf.RoundToInt(radians * Mathf.Rad2Deg / 45f) + 8) % 8;
        float angle = octant * Mathf.PI / 4f;
        Vector3 snapped = (forward * Mathf.Cos(angle) + right * Mathf.Sin(angle)).normalized;
        if (IsSpawned) networkDodgeDirection.Value = snapped;
        else offlineDodgeDirection = snapped;
        if (!IsDodging) dodgeReturnRelaxed = Current == Phase.Relaxed || Current == Phase.ExitCombat;
        if (IsSpawned) networkDodgeSequence.Value++;
        else offlineDodgeSequence++;
        bufferedDodge = 0;
        pendingParryUntil = 0;
        guardHeld = false;
        CancelTurn();
        SetPhase((Phase)((int)(roll ? Phase.DodgeRollForward : Phase.DodgeForward) + octant));
        return true;
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void RequestCombatRpc(byte action, bool locked, ulong targetId)
    {
        CombatHealth selected = null;
        if (locked && NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(targetId, out var target))
            selected = target.GetComponent<CombatHealth>();
        Accept(action, selected, locked);
    }

    private void Accept(byte action, CombatHealth selected = null, bool locked = false)
    {
        if (action == 4)
        {
            guardHeld = false;
            // Releasing a tap must not erase a buffered deflection.
            guardComboUntil = 0;
            if (Current == Phase.BlockIdle || Current == Phase.BlockEnter)
                SetPhase(Phase.BlockExit);
            return;
        }
        if (action == 3 || action == 5)
        {
            guardHeld = true;
            if (!CanStart()) return;
            if (Current == Phase.QuickHeavy || Current == Phase.Heavy || Current == Phase.HeavyRepeat)
                attackOverridesGuard = true;
            if (action == 3 && CanBeginParryFromPhase())
            {
                TryBeginParry();
                return;
            }
            if (action == 3 && (IsDodging || IsStrikePhase || Current == Phase.Recovery || Current == Phase.Recovery2))
                pendingParryUntil = CombatClock + 0.12;
            else if (!IsDefense(Current))
                TryBeginGuard();
            return;
        }
        if (action > 2 || !CanStart()) return;
        // Stamp the light request on authority. Old combo taps never become finishers.
        double tap = CombatClock;
        if (action == 1)
        {
            bool fresh = tap - lastLight >= .17;
            lastLight = tap;
            if (!fresh) tap = -10;
            if (fresh && queuedAttack != 2 && TryRiposte(selected, locked, tap)) return;
            if (fresh && CanBufferAttack)
            {
                // Bind a buffered finisher to a break already visible at the tap.
                // A strike can cause a break later in this same server tick.
                selected = FindRiposte(selected, locked);
                locked = true;
                if (selected == null) tap = -10;
            }
            if (fresh && queuedAttack == 1 && queuedLightAt < tap)
            {
                queuedTarget = selected;
                queuedLocked = locked;
                queuedLightAt = tap;
            }
        }
        if (action == 0 && (guardHeld || IsDefense(Current))) return;
        if (action != 0 && (CanAttackFromDefense || Current == Phase.Parry))
        {
            Phase next = action == 2 ? Phase.Heavy : Phase.Light;
            if (action == 1 && guardHeld && Current == Phase.BlockIdle &&
                CombatClock < guardComboUntil)
                next = guardComboNext;
            if (!TryPayAttack(next)) return;
            attackOverridesGuard = true;
            pendingParryUntil = 0;
            SetPhase(next);
            return;
        }
        if (DodgeCancelable && action != 0)
        {
            Phase next = action == 1 ? Phase.Light : Phase.Heavy;
            if (!TryPayAttack(next)) return;
            attackOverridesGuard = guardHeld;
            bufferedDodge = 0;
            SetPhase(next);
            return;
        }
        if (IsBusy)
        {
            // One pending attack, first valid input wins. Authority owns execution.
            if (CanBufferAttack && action != 0 && queuedAttack == 0)
            {
                queuedAttack = action;
                queuedLightAt = tap;
                queuedLocked = locked;
                queuedTarget = selected;
            }
            return;
        }
        if (action == 0)
            SetPhase(Current == Phase.Stowed ? Phase.Drawing : Phase.Stowing);
        else
        {
            Phase next = Current == Phase.Stowed ? (action == 1 ? Phase.QuickLight : Phase.QuickHeavy) :
                (action == 1 ? Phase.Light : Phase.Heavy);
            if (!TryPayAttack(next)) return;
            attackOverridesGuard = guardHeld;
            SetPhase(next);
        }
    }

    // An attack started from guard must finish its damaging frames and
    // enough follow-through to return naturally, without the full recovery.
    // The blade sample from the preceding LateUpdate must reach the end of
    // the hit window before changing phase and resetting its history.
    private bool CanRestoreHeldGuardAfterAttack()
    {
        // A deliberate buffered follow-up keeps the normal authored combo link.
        // Return to guard early only when no follow-up has been requested.
        if (!guardHeld || !attackOverridesGuard || queuedAttack != 0 || HitstopActive || !CanStart())
            return false;
        // Light 1 and 2 have authored follow-through plus separate recovery
        // clips. Let the swing finish and play the first six recovery frames.
        if (Current == Phase.Light || Current == Phase.Light2)
            return false;
        if (Current == Phase.Recovery || Current == Phase.Recovery2)
            return PhaseFrame >= 6f;

        // Light 3 and both heavy phases contain their own recovery. Use
        // their authored cancel points rather than cutting off at impact.
        if (!GetHitWindow(out _, out float end, out _))
            return false;
        float returnFrame = Current == Phase.Light3 ? 26f :
            (Current == Phase.Heavy || Current == Phase.HeavyRepeat) ? 55f : end;
        if (PhaseFrame < returnFrame)
            return false;
        if (previousBladeValid && previousBladePhase == (int)Current && previousBladeFrame < end)
            return false;
        return true;
    }

    private void TryBeginGuard()
    {
        if (!guardHeld || attackOverridesGuard || !CanStart() || !CanInterruptForDefense()) return;
        if (Current == Phase.Stowed) SetPhase(Phase.GuardQuickDraw);
        else SetPhase(Phase.BlockEnter);
    }

    private bool CanBeginParryFromPhase() =>
        Current == Phase.BlockEnter || Current == Phase.BlockIdle ||
        Current == Phase.BlockReaction || Current == Phase.ParryReaction ||
        Current == Phase.Parry || CanInterruptForDefense();

    private void TryBeginParry()
    {
        pendingParryUntil = 0;
        if (!CanStart() || !CanBeginParryFromPhase()) return;
        if (Current == Phase.Stowed)
        {
            SetPhase(Phase.Drawing);
            return;
        }
        if (CombatClock < nextParryAllowedAt || CurrentStamina < parryStaminaCost)
        {
            if (guardHeld && !IsDefense(Current)) TryBeginGuard();
            return;
        }
        nextParryAllowedAt = CombatClock + parryRearmSeconds;
        parryOpenedAt = requestedParryTime >= 0 ? requestedParryTime : CombatClock;
        parryClosedAt = parryOpenedAt + parryWindowSeconds;
        SetPhase(Phase.Parry);
    }

    private void SetPhase(Phase phase)
    {
#if UNITY_EDITOR || DEBUG
        if (phase != Current) DevConsole.RecordPhase(this, phase.ToString());
#endif
        if (PerformingRiposte || (Paired && IsGuardBrokenPhase)) ReleaseRiposte();
        if (IsGuardBrokenPhase || phase == Phase.GuardBreak) SetRecoveryPose(false);
        if (phase != Phase.Parry && phase != Phase.BlockIdle && phase != Phase.BlockExit)
            parryClosedAt = -100;
        guardComboUntil = 0;
        if (phase == Phase.Ready || phase == Phase.Relaxed || phase == Phase.Stowed || IsDefense(phase) || IsDodgePhase(phase) ||
            phase == Phase.GuardBreak || phase == Phase.GuardBreakUnarmed || IsReactionPhase(phase))
            attackOverridesGuard = false;
        ResetBladeSweep();
        hitstopIssued = false;
        if (IsSpawned)
            networkPhase.Value = (byte)phase;
        else
            offlinePhase = phase;

        if (phase != Phase.BlockedRecoil)
        {
            queuedAttack = 0;
            queuedTarget = null;
            queuedLocked = false;
        }
        if (IsReactionPhase(phase))
        {
            remaining = phaseDuration = CombatHealth.ReactionDuration(CurrentReaction);
            return;
        }
        if (IsDodgePhase(phase))
        {
            remaining = DodgeDuration(phase);
            phaseDuration = remaining;
            return;
        }
        switch (phase)
        {
            case Phase.Drawing:
            case Phase.Stowing: remaining = 0.8f; break;
            case Phase.QuickLight:
            case Phase.QuickHeavy:
            case Phase.GuardQuickDraw: remaining = 0.367f; break;
            case Phase.Light: remaining = 19f / 30f; break;
            case Phase.Light2: remaining = 15f / 30f; break;
            case Phase.Light3: remaining = 39f / 30f; break;
            case Phase.Heavy:
            case Phase.HeavyRepeat: remaining = 2.4f; break;
            case Phase.Recovery:
            case Phase.Recovery2: remaining = 0.7f; break;
            case Phase.ExitCombat: remaining = 0.6f; break;
            case Phase.Ready: remaining = Mathf.Max(1f, combatReadyTimeoutSeconds); break;
            case Phase.Parry: remaining = parryWindowSeconds; break;
            case Phase.BlockEnter: remaining = 0.167f; break;
            case Phase.BlockIdle: remaining = 0f; break;
            case Phase.BlockExit: remaining = 0.233f; break;
            case Phase.BlockedRecoil: remaining = .30f; break;
            case Phase.ParriedRecoil: remaining = 22f / 30f; break;
            case Phase.BlockReaction: remaining = 0.433f; break;
            case Phase.ParryReaction: remaining = 0.4f; break;
            case Phase.GuardBreak:
            case Phase.GuardBreakUnarmed: remaining = health.BreakDuration; break;
            default: remaining = 0f; break;
        }
        phaseDuration = remaining;
    }

    // Called on the authority at the threshold, before any subsequent hit can queue a fall.
    internal void OnPostureThreshold()
    {
#if UNITY_EDITOR || DEBUG
        DevConsole.RecordPhase(this, $"Posture threshold in {Current}, pending={pendingDamageReaction}, protected={ProtectedDefenseAction}");
#endif
        if (!CombatHealth.IsDeathReaction(pendingDamageReaction))
            pendingDamageReaction = CombatReaction.None;
    }

    internal string GuardRejection => !isActiveAndEnabled ? "inactive defender" :
        !IsGuardBrokenPhase ? $"break pending ({Current})" :
        ReactionActive ? $"reaction {CurrentReaction}, pending {pendingDamageReaction}" : null;

    private void AdvancePhase()
    {
        bool rebound = blockedPending;
        blockedPending = false;
        if (health != null && health.IsPostureBroken && !IsGuardBrokenPhase && !ProtectedDefenseAction &&
            !Paired && !PerformingRiposte && !CombatHealth.IsGroundReaction(CurrentReaction) &&
            !CombatHealth.IsDeathReaction(CurrentReaction))
        {
            // Defer the phase switch until Update so a hit resolver never
            // clears blade sweep history while it is enumerating the swing.
            bool inHand = sword != null && handSocket != null ? sword.parent == handSocket : WeaponDrawn;
            parried = false;
            pendingParryUntil = 0;
            bufferedDodge = 0;
            CancelTurn();
            SetPhase(inHand ? Phase.GuardBreak : Phase.GuardBreakUnarmed);
#if UNITY_EDITOR || DEBUG
            DevConsole.RecordPhase(this, $"Entered {Current}, {remaining:F2}s, eligible={health.ValidVictim}, pending={pendingDamageReaction}");
#endif
            return;
        }
        if (AdvanceDamageReaction()) { parried = false; return; }
        if (PerformingRiposte) { AdvanceRiposte(); return; }
        if (parried)
        {
            parried = false;
            if (health != null && !health.IsPostureBroken && (IsStrikePhase || Current == Phase.Recovery || Current == Phase.Recovery2))
            {
                SetPhase(Phase.ParriedRecoil);
                return;
            }
        }
        if (rebound && IsStrikePhase)
        {
            blockedStrike = Current;
            float cancel = Current == Phase.Light ? 18 : Current == Phase.Light2 ? 14 :
                Current == Phase.Light3 ? 26 : 55;
            blockedCancelFrame = Mathf.Clamp(cancel - PhaseFrame, 1f, 9f);
            SetPhase(Phase.BlockedRecoil);
            return;
        }
        if (IsGuardBrokenPhase)
        {
            if (Paired) return;
            if (health != null && !health.IsPostureBroken) remaining = 0;
            if (remaining <= 17f / 30f) SetRecoveryPose(true);
            remaining -= Time.deltaTime * CombinedImpactRate;
            if (remaining <= 0f)
            {
                bool armed = Current == Phase.GuardBreak;
                if (health != null) health.CompletePostureBreak("window expired");
                SetPhase(armed ? (guardHeld ? Phase.BlockEnter : Phase.Ready) : Phase.Stowed);
            }
            return;
        }
        if (bufferedDodge != 0)
        {
            if (CombatClock > bufferedDodgeExpires) bufferedDodge = 0;
            else if (WeaponDrawn && CanInterruptForDodge() && CanStart())
            {
                if (StartDodge(bufferedDodge == 2, bufferedDodgeDirection)) return;
            }
        }
        // Blend directly back into guard when no follow-up is queued. Retain
        // the next light in the chain for a short window across that guard pose.
        if (CanRestoreHeldGuardAfterAttack())
        {
            Phase nextLight = Current == Phase.Light || Current == Phase.Recovery ? Phase.Light2 :
                Current == Phase.Light2 || Current == Phase.Recovery2 ? Phase.Light3 : Phase.Light;
            SetPhase(Phase.BlockIdle);
            if (nextLight != Phase.Light)
            {
                guardComboNext = nextLight;
                guardComboUntil = CombatClock + GuardComboContinuationSeconds;
            }
            return;
        }
        if (pendingParryUntil > 0)
        {
            if (CombatClock > pendingParryUntil) pendingParryUntil = 0;
            else if (CanBeginParryFromPhase() && CanStart())
            {
                TryBeginParry();
                return;
            }
        }
        if (guardHeld && !attackOverridesGuard && !IsDefense(Current) && CanInterruptForDefense() && CanStart())
        {
            TryBeginGuard();
            return;
        }
        if (Current == Phase.Ready)
        {
            remaining -= Time.deltaTime;
            if (remaining <= 0f) SetPhase(Phase.ExitCombat);
            return;
        }
        if (Current == Phase.BlockIdle)
        {
            if (!guardHeld) SetPhase(Phase.BlockExit);
            return;
        }
        if (!IsBusy)
            return;
        remaining -= Current == Phase.Parry ? Time.unscaledDeltaTime : Time.deltaTime * CombinedImpactRate * PhaseSpeedMultiplier * (IsStrikePhase ? StrikeRate(PhaseFrame) : 1f);
        if (queuedAttack != 0 && TryExecuteQueuedAttack()) return;
        if (remaining > 0f)
            return;
        switch (Current)
        {
            case Phase.Drawing:
            case Phase.GuardQuickDraw: SetPhase(guardHeld ? Phase.BlockEnter : Phase.Relaxed); break;
            case Phase.Parry: SetPhase(guardHeld ? Phase.BlockIdle : Phase.BlockExit); break;
            case Phase.BlockEnter: SetPhase(guardHeld ? Phase.BlockIdle : Phase.BlockExit); break;
            case Phase.BlockedRecoil:
            case Phase.ParriedRecoil:
            case Phase.BlockExit: SetPhase(Phase.Ready); break;
            case Phase.BlockReaction:
            case Phase.ParryReaction: SetPhase(guardHeld ? Phase.BlockIdle : Phase.BlockExit); break;
            case Phase.Stowing: SetPhase(Phase.Stowed); break;
            case Phase.QuickLight: SetPhase(Phase.Light); break;
            case Phase.QuickHeavy: SetPhase(Phase.Heavy); break;
            case Phase.Light: SetPhase(Phase.Recovery); break;
            case Phase.Light2: SetPhase(Phase.Recovery2); break;
            case Phase.Light3:
            case Phase.Recovery2: SetPhase(Phase.Ready); break;
            case Phase.Heavy:
                if (queuedAttack == 2 && CanStart() && TryPayAttack(Phase.HeavyRepeat)) SetPhase(Phase.HeavyRepeat);
                else SetPhase(Phase.Ready);
                break;
            case Phase.HeavyRepeat:
                if (queuedAttack == 2 && CanStart() && TryPayAttack(Phase.Heavy)) SetPhase(Phase.Heavy);
                else SetPhase(Phase.Ready);
                break;
            case Phase.Recovery: SetPhase(Phase.Ready); break;
            case Phase.ExitCombat: SetPhase(Phase.Relaxed); break;
            default:
                if (IsDodging) SetPhase(dodgeReturnRelaxed ? Phase.Relaxed : Phase.Ready);
                break;
        }
    }

    private bool TryExecuteQueuedAttack()
    {
        float frame = PhaseFrame;
        if (queuedAttack == 1 && CanBufferAttack && !RiposteWindow && remaining > 0f) return false;
        if (queuedAttack == 1 && queuedLightAt >= 0 && TryRiposte(queuedTarget, queuedLocked, queuedLightAt))
        {
            queuedAttack = 0;
            queuedTarget = null;
            queuedLocked = false;
            return true;
        }
        bool open = Current == Phase.BlockedRecoil ? frame >= blockedCancelFrame : Current == Phase.Light ? frame >= 18f :
            Current == Phase.Light2 ? frame >= 14f : RecoveryCancelable;
        if (!open) return false;
        if (!CanStart()) { queuedAttack = 0; return false; }
        Phase source = Current == Phase.BlockedRecoil ? blockedStrike : Current;
        Phase next = queuedAttack == 2 ? Phase.Heavy :
            source == Phase.Light || source == Phase.Recovery ? Phase.Light2 :
            source == Phase.Light2 || source == Phase.Recovery2 ? Phase.Light3 : Phase.Light;
        if (Current == Phase.Heavy && next == Phase.Heavy) next = Phase.HeavyRepeat;
        if (!TryPayAttack(next)) { queuedAttack = 0; return false; }
        SetPhase(next);
        return true;
    }

    // Called once by the locally controlled movement controller. No root motion.
    public Vector3 ConsumeAttackDisplacement(float deltaTime)
    {
        if (IsDodging)
        {
            if (motionPhase != (int)Current || motionDodgeSequence != DodgeSequence)
            {
                motionDodgeSequence = DodgeSequence;
                motionPhase = (int)Current;
                motionProgress = 0f;
                lungeDistance = 0f;
            }
            motionProgress += deltaTime * CombinedImpactRate;
            float dodgeProgress = Mathf.Clamp01(motionProgress / (DodgeCancelFrame / 30f));
            float eased = IsDodgeRoll ? Mathf.SmoothStep(0f, 1f, dodgeProgress) : 1f - (1f - dodgeProgress) * (1f - dodgeProgress);
            float targetDistance = (IsDodgeRoll ? extendedDodgeRollDistance : quickstepDistance) * eased;
            float dodgeStep = Mathf.Max(0f, targetDistance - lungeDistance);
            lungeDistance = targetDistance;
            return DodgeWorldDirection * dodgeStep;
        }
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
        motionProgress += deltaTime * 30f * attackPlaybackRate;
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
        if (animator == null || (presented == (int)Current &&
            (Current != Phase.BlockReaction || shownBlock == BlockEvent) &&
            (!IsDodging || presentedDodgeSequence == DodgeSequence)))
            return;
        if (IsDodging) presentedDodgeSequence = DodgeSequence;
        bool initial = presented < 0;
        Phase previous = initial ? Phase.Stowed : (Phase)presented;
        bool fromReaction = IsReactionPhase(previous);
        CombatReaction previousReaction = fromReaction ?
            (CombatReaction)((int)previous - (int)Phase.HitReactionFront + 1) : CombatReaction.None;
        float reactionBlend = CombatHealth.ReactionBlendSeconds(previousReaction, CurrentReaction);
        presented = (int)Current;
        attackPresentationElapsed = 0f;

        // Blend presentation only; authoritative dodge timing is unchanged.
        bool rollFromCommittedPose = IsDodgePhase(previous) ||
            previous == Phase.Light || previous == Phase.Light2 || previous == Phase.Light3 ||
            previous == Phase.Heavy || previous == Phase.HeavyRepeat ||
            previous == Phase.Recovery || previous == Phase.Recovery2;
        float dodgeEntryBlend = IsDodgeRoll
            ? (rollFromCommittedPose ? rollCancelBlendSeconds : rollEntryBlendSeconds)
            : (IsDodgePhase(previous) ? 0.10f : 0.08f);

        animator.SetBool("WeaponDrawn", WeaponDrawn);
        animator.SetBool("InCombat", InCombat || LockedCombatStance);
        animator.SetInteger("AttackIndex", 0);
        animator.ResetTrigger("Attack");
        animator.ResetTrigger("DrawWeapon");
        animator.ResetTrigger("QuickDraw");
        animator.ResetTrigger("StowWeapon");
        if (handlingLayer >= 0 && !Handling && !IsDefense(Current))
        {
            if (PerformingRiposte)
            {
                FadeHandling(0f, .08f);
            }
            else if (IsReactionPhase(Current))
            {
                // Blend out the guard/draw arm overlay together with the full-body hit pose.
                FadeHandling(0f, Mathf.Min(0.12f, reactionBlend));
            }
            else if (MovementCommitted && !IsDodging && IsDefense(previous) && (IsStrikePhase || IsGuardBrokenPhase))
            {
                // Blend the visible guard pose into the strike instead of dropping the overlay.
                FadeHandling(0f, 0.12f);
            }
            else if (MovementCommitted && !IsDodging)
            {
                // Never let the handling overlay override a committed attack.
                handlingWeight = 0f;
                FadeHandling(0f, 0.001f);
                animator.SetLayerWeight(handlingLayer, 0f);
            }
            else
            {
                FadeHandling(0f, IsDodging ? (IsDodgeRoll ? dodgeEntryBlend : 0.08f) : previous == Phase.ExitCombat ? 0.32f : lastHandlingPhase == Phase.Drawing ? 0.22f : 0.25f);
            }
        }
        // Disengagement uses one continuous base-layer pose blend. Do not
        // introduce an independent sword-arm pose through the handling layer.
        if (PerformingRiposte || Current == Phase.ParriedRecoil || Current == Phase.BlockedRecoil)
        {
            expectedAttackState = 0;
            if (!PerformingRiposte) animator.CrossFadeInFixedTime("Base Layer." + Current, .075f, 0, 0);
            return;
        }
        if (Current == Phase.ExitCombat)
        {
            expectedAttackState = 0;
            lastHandlingPhase = Current;
            if (handlingLayer >= 0)
                FadeHandling(0f, 0.12f);
            BlendLocomotion(LockedCombatStance ? ReadyState : RelaxedState, 0.38f);
            return;
        }
        if (IsDodging)
        {
            expectedAttackState = 0;
            lastHandlingPhase = Current;
            int dodgeState = Animator.StringToHash("Base Layer.ShortswordCombat." + Current);
            if (animator.HasState(0, dodgeState))
                animator.CrossFadeInFixedTime(dodgeState, dodgeEntryBlend, 0, 0f);
            else Debug.LogError("[Combat] Missing dodge Animator state: " + Current, this);
            return;
        }
        if (IsReactionPhase(Current))
        {
            expectedAttackState = 0;
            int reactionState = Animator.StringToHash("Base Layer." + Current);
            if (animator.HasState(0, reactionState))
                animator.CrossFadeInFixedTime(reactionState, reactionBlend, 0, 0f);
            else Debug.LogError("[Combat] Missing reaction Animator state: " + Current, this);
            return;
        }
        if (IsGuardBrokenPhase)
        {
            expectedAttackState = 0;
            if (handlingLayer >= 0 && !IsDefense(previous))
            {
                handlingWeight = 0f;
                FadeHandling(0f, 0.001f);
                animator.SetLayerWeight(handlingLayer, 0f);
            }
            int breakState = Animator.StringToHash("Base Layer.GuardBreak");
            if (animator.HasState(0, breakState))
                animator.CrossFadeInFixedTime(breakState, 0.10f, 0, 0f);
            else Debug.LogError("[Combat] Missing posture break Animator state.", this);
            return;
        }
        if (IsDefense(Current) && handlingLayer >= 0)
        {
            expectedAttackState = 0;
            // Match the upper-body fade to the outgoing pose instead of
            // snapping the sword arm into guard while the base is still blending.
            bool fromAttack = previous == Phase.Light || previous == Phase.Light2 ||
                previous == Phase.Light3 || previous == Phase.Heavy ||
                previous == Phase.HeavyRepeat || previous == Phase.Recovery ||
                previous == Phase.Recovery2;
            bool enteringParry = Current == Phase.Parry;
            bool returningToGuard = (Current == Phase.BlockIdle && fromAttack) ||
                (Current == Phase.BlockEnter && (fromAttack || previous == Phase.Ready));
            bool fromHeavy = previous == Phase.Heavy || previous == Phase.HeavyRepeat;
            float poseBlend = returningToGuard ? (fromHeavy ? 0.20f : 0.16f) :
                enteringParry ? 0.045f : 0.10f;
            bool parryToGuard = (previous == Phase.Parry || previous == Phase.ParryReaction) &&
                (Current == Phase.BlockIdle || Current == Phase.BlockEnter);
            if (parryToGuard) poseBlend = 0.22f;
            if (fromReaction) poseBlend = reactionBlend;
            FadeHandling(1f, poseBlend);
            if (fromReaction)
                animator.CrossFadeInFixedTime(ReadyState, poseBlend, 0, 0f);
            else
                BlendLocomotion(ReadyState, returningToGuard ? poseBlend :
                    enteringParry ? (fromAttack ? 0.13f : 0.09f) : 0.16f);
            shownBlock = BlockEvent;
            int overlayState = Animator.StringToHash("Weapon Handling." +
                (Current == Phase.BlockReaction ? BlockNames[shownBlock & 3] : Current.ToString()));
            if (handlingWeight > 0.001f)
                animator.CrossFadeInFixedTime(overlayState, enteringParry ? 0.035f : parryToGuard ? poseBlend : 0.10f, handlingLayer, 0f);
            else
                animator.Play(overlayState, handlingLayer, 0f);
            return;
        }
        if (Handling && handlingLayer >= 0)
        {
            lastHandlingPhase = Current;
            FadeHandling(1f, Current == Phase.ExitCombat ? 0.30f : 0.15f);
            string overlay = Current == Phase.Drawing ? "NormalDraw" : Current == Phase.Stowing ? "StowWeapon" : "ExitCombat";
            string baseState = Current == Phase.Stowing ? "Base Layer.Locomotion" : "Base Layer.ShortswordHandling.RelaxedLocomotion";
            BlendLocomotion(Animator.StringToHash(baseState), Current == Phase.ExitCombat ? 0.38f : 0.15f);
            int overlayState = Animator.StringToHash("Weapon Handling." + overlay);
            if (handlingWeight > 0.001f)
                animator.CrossFadeInFixedTime(overlayState, Current == Phase.ExitCombat ? 0.20f : 0.10f, handlingLayer, 0f);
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
            case Phase.Relaxed:
                state = LockedCombatStance ? "Base Layer.ShortswordCombat.CombatIdle" : "Base Layer.ShortswordHandling.RelaxedLocomotion";
                blend = previous == Phase.ExitCombat ? 0.30f : 0.08f;
                break;
            case Phase.Stowing: state = "Base Layer.ShortswordHandling.StowWeapon"; break;
            case Phase.QuickLight:
            case Phase.GuardQuickDraw:
            case Phase.QuickHeavy: state = "Base Layer.ShortswordHandling.QuickDraw"; break;
            case Phase.Light: state = "Base Layer.ShortswordCombat.LightAttack01"; blend = 0.02f; break;
            case Phase.Light2: state = "Base Layer.ShortswordCombat.LightAttack02"; blend = 0.02f; break;
            case Phase.Light3: state = "Base Layer.ShortswordCombat.LightAttack03"; blend = 0.02f; break;
            case Phase.Recovery2: state = "Base Layer.ShortswordCombat.Recovery02"; blend = 0.0333f; break;
            case Phase.HeavyRepeat: state = "Base Layer.ShortswordCombat.HeavyAttackRepeat"; blend = 0.18f; break;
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
                blend = IsDefense(previous) ? 0.12f : heavy ? 0.18f : 0.12f;
        }
        else if (Current == Phase.Ready)
            blend = 0.14f;
        int target = Animator.StringToHash(state);
        expectedAttackState = light || heavy ? target : 0;
        bool completedAction = previous == Phase.Riposte || previous == Phase.ParriedRecoil ||
            previous == Phase.BlockedRecoil || previous == Phase.GuardBreak || previous == Phase.GuardBreakUnarmed;
        if (completedAction && IsLocomotionState(target))
            animator.CrossFadeInFixedTime(target, .10f, 0, 0f);
        else if (fromReaction && IsLocomotionState(target))
            animator.CrossFadeInFixedTime(target, reactionBlend, 0, 0f);
        else if (IsLocomotionState(target))
            BlendLocomotion(target, blend);
        else
            animator.CrossFadeInFixedTime(target, blend, 0, 0f);
    }
}
