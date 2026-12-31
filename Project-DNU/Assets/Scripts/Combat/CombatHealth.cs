using System;
using UnityEngine;
using Unity.Netcode;

public enum CombatReaction : byte
{
    None, HitReactionFront, HitReactionBack, HitReactionLeft, HitReactionRight,
    HeavyStagger, KnockdownFront, KnockdownBack, GetUpFront, GetUpBack, DeathFront, DeathBack
}

public enum CombatDebugHealthMode : byte { Normal, GodMode, SlowHeal }

[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed partial class CombatHealth : NetworkBehaviour
{
    [Header("Health Configuration")]
    [SerializeField, Min(1f)]
    private float maxHealth = 100f;

    private readonly NetworkVariable<float> networkHealth =
        new NetworkVariable<float>(
            100f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

    private float offlineHealth;
    // Development-only, per-player health controls. The server owns all changes.
    private readonly NetworkVariable<byte> networkDebugHealthMode = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Owner, NetworkVariableWritePermission.Server);
    private CombatDebugHealthMode offlineDebugHealthMode;
    private float debugHealClock;
    private const float DebugHealPerSecond = 5f;
    public CombatDebugHealthMode DebugHealthMode => IsSpawned ?
        (CombatDebugHealthMode)networkDebugHealthMode.Value : offlineDebugHealthMode;
    public bool DebugGodMode => (Application.isEditor || Debug.isDebugBuild) &&
        impactCombat != null && DebugHealthMode == CombatDebugHealthMode.GodMode;

#if UNITY_EDITOR || DEBUG
    internal bool SetDebugMode(CombatDebugHealthMode mode)
    {
        if (!DevConsole.Enabled || impactCombat == null || !CanModifyHealth() || InPair) return false;
        if (IsSpawned) networkDebugHealthMode.Value = (byte)mode;
        else offlineDebugHealthMode = mode;
        debugHealClock = 0f;
        if (mode == CombatDebugHealthMode.GodMode)
        {
            if (IsDead) TryRevive();
            else TryRestoreFullHealth();
        }
        return true;
    }
#endif

    private void UpdateDebugHealth()
    {
        if ((!Application.isEditor && !Debug.isDebugBuild) || impactCombat == null ||
            !CanModifyHealth() || IsDead || DebugHealthMode != CombatDebugHealthMode.SlowHeal ||
            CurrentHealth >= MaxHealth) { debugHealClock = 0f; return; }
        debugHealClock += Time.deltaTime;
        if (debugHealClock >= 0.2f)
        {
            TryHeal(DebugHealPerSecond * debugHealClock);
            debugHealClock = 0f;
        }
    }

    // Dummy reactions are replicated independently; player phases are owned by PlayerCombat.
    private readonly NetworkVariable<byte> networkDummyReaction = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private CombatReaction offlineDummyReaction, presentedDummyReaction;
    private float dummyReactionRemaining;
    private double dummyReactionResistUntil;
    private CombatReaction DummyReaction => IsSpawned ? (CombatReaction)networkDummyReaction.Value : offlineDummyReaction;

    public static bool IsDeathReaction(CombatReaction reaction) => reaction == CombatReaction.DeathFront || reaction == CombatReaction.DeathBack;
    public static bool IsGroundReaction(CombatReaction reaction) => reaction >= CombatReaction.KnockdownFront && reaction <= CombatReaction.GetUpBack;
    public static bool IsLightReaction(CombatReaction reaction) => reaction >= CombatReaction.HitReactionFront && reaction <= CombatReaction.HitReactionRight;


    // Presentation only. Keep the authored phase lengths and damage timing intact.
    public static float ReactionBlendSeconds(CombatReaction previous, CombatReaction next)
    {
        if (next == CombatReaction.GetUpFront || next == CombatReaction.GetUpBack) return 0.22f;
        if (next == CombatReaction.KnockdownFront || next == CombatReaction.KnockdownBack) return 0.17f;
        if (IsDeathReaction(next)) return 0.18f;
        if (next == CombatReaction.HeavyStagger) return 0.14f;
        if (IsLightReaction(next)) return 0.09f;
        if (next == CombatReaction.None && previous != CombatReaction.None)
            return IsGroundReaction(previous) ? 0.26f : 0.18f;
        return 0.10f;
    }

    public static float ReactionDuration(CombatReaction reaction)
    {
        if (IsLightReaction(reaction)) return 15f / 30f;
        if (reaction == CombatReaction.HeavyStagger) return 31f / 30f;
        if (reaction == CombatReaction.KnockdownFront || reaction == CombatReaction.KnockdownBack) return 28f / 30f + 0.35f;
        if (reaction == CombatReaction.GetUpFront || reaction == CombatReaction.GetUpBack) return 51f / 30f;
        if (IsDeathReaction(reaction)) return 45f / 30f;
        return 0f;
    }

    public void RegisterDamageReaction(Transform attackerRoot, float baseDamage, bool wasBroken, bool blocked)
    {
        if (!CanModifyHealth()) return;
        Vector3 local = attackerRoot != null ? transform.InverseTransformDirection(attackerRoot.position - transform.position) : Vector3.forward;
        // Flinches use the incoming hit direction; falls use the landing pose.
        // A frontal strike sends the character onto their back, and vice versa.
        bool fromBack = local.z < 0f;
        CombatReaction reaction;
        if (IsDead) reaction = fromBack ? CombatReaction.DeathFront : CombatReaction.DeathBack;
        else if (wasBroken && !blocked)
            // Only a clean follow-up or completed riposte can consume a break.
            reaction = fromBack ? CombatReaction.KnockdownFront : CombatReaction.KnockdownBack;
        else if (blocked) return;
        else if (IsPostureBroken) return; // The guard-break animation has priority.
        else if (baseDamage >= 40f) reaction = CombatReaction.HeavyStagger;
        else if (Mathf.Abs(local.x) > Mathf.Abs(local.z))
            reaction = local.x < 0f ? CombatReaction.HitReactionLeft : CombatReaction.HitReactionRight;
        else reaction = fromBack ? CombatReaction.HitReactionBack : CombatReaction.HitReactionFront;

        if (impactCombat != null) impactCombat.QueueDamageReaction(reaction);
        else if (trainingDummy)
        {
            if (IsDeathReaction(reaction))
            {
                if (!IsDeathReaction(DummyReaction)) SetDummyReaction(reaction);
            }
            else if (!IsGroundReaction(DummyReaction) &&
                (IsGroundReaction(reaction) || (ImpactClock >= dummyReactionResistUntil && DummyReaction == CombatReaction.None)))
            {
                if (IsGroundReaction(reaction)) CompletePostureBreak("follow-up knockdown");
                SetDummyReaction(reaction);
            }
        }
    }

    private void SetDummyReaction(CombatReaction reaction)
    {
        if (IsSpawned) networkDummyReaction.Value = (byte)reaction;
        else offlineDummyReaction = reaction;
        dummyReactionRemaining = ReactionDuration(reaction);
    }

    private void UpdateDummyReaction()
    {
        if (!trainingDummy || !CanModifyHealth()) return;
        CombatReaction reaction = DummyReaction;
        if (IsDead && !IsDeathReaction(reaction)) { SetDummyReaction(CombatReaction.DeathFront); return; }
        if (reaction == CombatReaction.None) return;
        if (IsPostureBroken && !IsGroundReaction(reaction) && !IsDeathReaction(reaction))
        {
            SetDummyReaction(CombatReaction.None);
            return;
        }
        // Death is authoritative at contact. Start its visual timer on release.
        if (fatalRiposte && InPair) return;
        dummyReactionRemaining -= Time.deltaTime * ReceivedImpactRate;
        if (IsDeathReaction(reaction))
        {
            if (!IsDead) SetDummyReaction(reaction == CombatReaction.DeathBack ? CombatReaction.GetUpBack : CombatReaction.GetUpFront);
            return;
        }
        if (dummyReactionRemaining > 0f) return;
        if (reaction == CombatReaction.KnockdownFront || reaction == CombatReaction.KnockdownBack)
            SetDummyReaction(reaction == CombatReaction.KnockdownBack ? CombatReaction.GetUpBack : CombatReaction.GetUpFront);
        else
        {
            SetDummyReaction(CombatReaction.None);
            dummyReactionResistUntil = ImpactClock + 0.65;
        }
    }


    [Header("Posture")]
    [SerializeField, Min(1f)] private float maxPosture = 100f;
    [SerializeField, Min(0f)] private float postureRecoveryPerSecond = 18f;
    [SerializeField, Min(0f)] private float postureRecoveryDelay = 1.5f;
    [SerializeField, Min(1f)] private float postureVulnerabilityMultiplier = 1.25f;
    [UnityEngine.Serialization.FormerlySerializedAs("dummyBreakSeconds")]
    [SerializeField, Min(0.9f)] private float postureBreakSeconds = 3f;
    internal float BreakDuration => postureBreakSeconds;
    internal double BrokenAt { get; private set; }
    private float dummyPoseAge;
    private int dummyPose;
    private readonly NetworkVariable<float> networkPosturePressure = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> networkPostureBroken = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private float offlinePosturePressure, dummyBreakRemaining;
    private bool offlinePostureBroken, presentedDummyBreak;
    private double postureRecoveryAt;
    public float MaxPosture => Mathf.Max(1f, maxPosture);
    public float PosturePressure => IsSpawned ? networkPosturePressure.Value : offlinePosturePressure;
    public float NormalizedPosture => Mathf.Clamp01(PosturePressure / MaxPosture);
    public bool IsPostureBroken => !IsDead && (IsSpawned ? networkPostureBroken.Value : offlinePostureBroken);
    public float PostureVulnerabilityMultiplier => Mathf.Max(1f, postureVulnerabilityMultiplier);

    private void SetPosturePressure(float pressure)
    {
        pressure = Mathf.Clamp(pressure, 0f, MaxPosture);
        if (IsSpawned) networkPosturePressure.Value = pressure;
        else offlinePosturePressure = pressure;
    }

    private void SetPostureBroken(bool broken)
    {
        if (IsSpawned) networkPostureBroken.Value = broken;
        else offlinePostureBroken = broken;
    }

    public void AddPosturePressure(float amount)
    {
        if (!CanModifyHealth() || IsDead || IsPostureBroken ||
            (impactCombat != null ? impactCombat.GroundReactionActive : IsGroundReaction(DummyReaction)) ||
            float.IsNaN(amount) || float.IsInfinity(amount) || amount <= 0f) return;
        SetPosturePressure(PosturePressure + amount);
        postureRecoveryAt = ImpactClock + postureRecoveryDelay;
        if (PosturePressure >= MaxPosture) ForcePostureBreak();
    }

    public void ForcePostureBreak()
    {
        if (!CanModifyHealth() || IsDead || IsPostureBroken) return;
        SetPosturePressure(MaxPosture);
        consumedBreak = false;
        if (impactCombat != null) impactCombat.OnPostureThreshold();
        SetPostureBroken(true);
#if UNITY_EDITOR || DEBUG
        DevConsole.Record("Combat",name + " posture broken");
#endif
        BrokenAt = ImpactClock;
        dummyBreakRemaining = BreakDuration;
    }

    public void CompletePostureBreak() => CompletePostureBreak("reset");

    internal void CompletePostureBreak(string reason)
    {
        if (!CanModifyHealth() || !IsPostureBroken) return;
#if UNITY_EDITOR || DEBUG
        DevConsole.Record("Combat", $"{name} break ended: {reason}, {BreakTimeLeft:F2}s left");
#endif
        ResetPosture();
        postureRecoveryAt = ImpactClock + postureRecoveryDelay;
    }

    private void ResetPosture()
    {
        SetPosturePressure(0f);
        SetPostureBroken(false);
        dummyBreakRemaining = 0f;
        postureRecoveryAt = 0;
    }

    private void UpdatePosture()
    {
        if (!CanModifyHealth() || IsDead) return;
        if (IsPostureBroken)
        {
            // PlayerCombat owns its authored break phase and releases posture
            // when it ends. Non-player health components use a timed break.
            if (impactCombat == null && !InPair)
            {
                dummyBreakRemaining -= Time.deltaTime * ReceivedImpactRate;
                if (dummyBreakRemaining <= 0f) CompletePostureBreak("window expired");
            }
            return;
        }
        if (PosturePressure > 0f && ImpactClock >= postureRecoveryAt)
            SetPosturePressure(PosturePressure - postureRecoveryPerSecond * Time.deltaTime);
    }

    // Both characters use the same server timestamp, including late observers.
    private readonly NetworkVariable<double> pairClock = new(-1);
    private readonly NetworkVariable<Vector3> pairFacing = new();
    private readonly NetworkVariable<float> pairRate = new(1);
    private double localClock = -1;
    private Vector3 localFacing;
    private float localRate;
    private double shownClock = -1;
    private CombatHealth claimant;
    private bool consumedBreak;
    // Only a fatal impact from this pair may outlive the victim's posture break.
    private bool fatalRiposte;
    internal bool RiposteVictimActive => IsPostureBroken || (fatalRiposte && IsDead);
    internal float BreakTimeLeft => impactCombat != null ? impactCombat.GuardTimeLeft : dummyBreakRemaining;
    internal bool InPair => PairStart >= 0;
    private double PairStart => IsSpawned ? pairClock.Value : localClock;
    internal Vector3 PairForward => IsSpawned ? pairFacing.Value : localFacing;
    internal float PairAge => (float)(ImpactClock - PairStart);
    internal float PairSpeed => IsSpawned ? pairRate.Value : localRate;
    internal const float Contact = 17f / 30f, Freeze = 0.105f, Hold = 1.5f, Length = Contact + Hold + 19f / 30f;
    internal float PairTime
    {
        get
        {
            float elapsed = PairAge - Contact / PairSpeed;
            if (elapsed < 0f) return Mathf.Max(0f, PairAge * PairSpeed);
            float active = Mathf.Max(0f, elapsed - Freeze);
            return Contact + Mathf.Min(active, Hold) + Mathf.Max(0f, active - Hold) * PairSpeed;
        }
    }
    internal string BreakRejection => !isActiveAndEnabled ? "inactive target" :
        IsDead ? "dead" : consumedBreak ? "break consumed" :
        !impactAnimator || !impactAnimator.HasState(0, VictimState) ? "missing victim state" :
        impactCombat ? impactCombat.GuardRejection : $"dummy reaction {DummyReaction}";
    internal bool ValidVictim => isActiveAndEnabled && !IsDead && IsPostureBroken &&
        !consumedBreak && impactAnimator != null && impactAnimator.HasState(0, VictimState) &&
        (impactCombat != null ? impactCombat.CanReceiveRiposte : DummyReaction == CombatReaction.None);
    // Capture both state hashes on the authority at claim time, independent of equipment replication order.
    private readonly NetworkVariable<int> pairState = new();
    private int localPairState;
    internal bool TryClaim(CombatHealth attacker, Vector3 forward, float rate, SwordDefinition sword)
    {
        if (!CanModifyHealth() || !ValidVictim || InPair || attacker == null || attacker == this ||
            attacker.InPair || attacker.IsDead || attacker.IsPostureBroken || !attacker.CanModifyHealth()) return false;
        int strike = sword ? Animator.StringToHash("Base Layer." + sword.riposteAttacker) : StrikeState;
        int reaction = sword ? Animator.StringToHash("Base Layer." + sword.riposteVictim) : VictimState;
        if (!attacker.impactAnimator || !attacker.impactAnimator.HasState(0, strike) ||
            !impactAnimator.HasState(0, reaction)) return false;
        claimant = attacker;
        double start = ImpactClock + (IsSpawned ? 0.10 : 0);
        SetPair(start, -forward, rate, reaction);
        attacker.SetPair(start, forward, rate, strike);
        return true;
    }
    private void SetPair(double start, Vector3 facing, float rate, int state = 0)
    {
        if (IsSpawned)
        {
            pairState.Value = state;
            pairFacing.Value = facing;
            pairRate.Value = rate;
            pairClock.Value = start;
        }
        else { localPairState = state; localClock = start; localFacing = facing; localRate = rate; }
    }
    internal bool ClaimedBy(CombatHealth actor) => InPair && claimant == actor && actor != null;
    internal bool CriticalHit(CombatHealth actor, float damage)
    {
        if (!ClaimedBy(actor) || !ValidVictim || !CanModifyHealth() || actor.IsDead ||
            PairTime < Contact || !float.IsFinite(damage) || damage <= 0) return false;
        consumedBreak = true;
        if (!TryApplyDamage(damage)) return false;
        if (IsDead)
        {
            fatalRiposte = ClaimedBy(actor);
            RegisterDamageReaction(actor.transform, damage, true, false);
        }
        return true;
    }
    internal void FinishRiposte(CombatHealth actor)
    {
        // Only normal completion may turn a consumed break into a fall.
        // Release first so a queued ground reaction cannot leave a stale claim.
        if (!CanModifyHealth() || !ClaimedBy(actor) || !consumedBreak ||
            !IsPostureBroken || IsDead || actor.IsDead || actor.IsPostureBroken) return;
        ReleasePair();
        RegisterDamageReaction(actor.transform, 0f, true, false);
    }

    internal void ReleasePair()
    {
        if (!InPair || !CanModifyHealth()) return;
        var other = claimant;
        claimant = null;
        fatalRiposte = false;
        SetPair(-1, Vector3.zero, 1);
        if (other != null && other.InPair) other.SetPair(-1, Vector3.zero, 1);
        if (consumedBreak && IsPostureBroken) CompletePostureBreak("riposte released");
    }

    private static readonly int VictimState = Animator.StringToHash("Base Layer.RiposteVictim");
    private static readonly int StrikeState = Animator.StringToHash("Base Layer.Riposte");
    internal void PresentPair(bool attacker)
    {
        if (impactAnimator == null || !InPair) return;
        float time = PairTime;
        int state = IsSpawned ? pairState.Value : localPairState;
        if (shownClock != PairStart)
        {
            shownClock = PairStart;
            impactAnimator.CrossFadeInFixedTime(state, attacker ? .11f : .075f, 0, time);
        }
        float after = PairAge - Contact / PairSpeed;
        impactAnimator.speed = PairAge < 0 || (after >= 0 && after < Freeze) ? 0 : (after >= Freeze && after < Freeze + Hold ? 1f : PairSpeed);
        var info = impactAnimator.GetCurrentAnimatorStateInfo(0);
        if (!impactAnimator.IsInTransition(0) && info.fullPathHash == state)
        {
            // Correct ordinary phase drift continuously rather than jumping across poses.
            float drift = time - info.normalizedTime * Length;
            if (Mathf.Abs(drift) > .18f)
                impactAnimator.Play(state, 0, Mathf.Clamp01(time / Length));
            else if (impactAnimator.speed > 0f)
                impactAnimator.speed *= 1f + Mathf.Clamp(drift * 6f, -.18f, .18f);
        }
    }
    private bool dummyPaired;
    private void UpdateVictim()
    {
        if (InPair && CanModifyHealth() && ((IsDead && !fatalRiposte) || !isActiveAndEnabled || PairTime > Length + .2f ||
            (impactCombat == null || !impactCombat.PerformingRiposte) &&
            (claimant == null || !claimant.InPair || claimant.IsDead || !claimant.isActiveAndEnabled ||
             !RiposteVictimActive || (DummyReaction != CombatReaction.None && !fatalRiposte))))
            ReleasePair();
        if (impactCombat != null) return;
        if (InPair && (!IsDead || trainingDummy))
        {
            dummyPaired = true;
            if (CanModifyHealth()) transform.rotation = Quaternion.RotateTowards(transform.rotation,
                Quaternion.LookRotation(PairForward), 480 * Time.deltaTime);
            PresentPair(false);
        }
        else if (dummyPaired)
        {
            dummyPaired = false;
            presentedDummyBreak = !IsPostureBroken;
            if (!trainingDummy && !IsDead) impactAnimator.CrossFadeInFixedTime("Base Layer.Idle", .12f);
        }
    }

    private void PresentDummyPosture()
    {
        if (!trainingDummy || impactAnimator == null) return;
        CombatReaction reaction = DummyReaction;
        bool broken = IsPostureBroken && reaction == CombatReaction.None;
        if (!broken || !presentedDummyBreak) dummyPoseAge = 0;
        else dummyPoseAge += Time.deltaTime * ReceivedImpactRate;
        int pose = !broken ? 0 : dummyPoseAge >= BreakDuration - 17f / 30f ? 2 : dummyPoseAge >= .42f ? 1 : 0;
        if (presentedDummyBreak == broken && presentedDummyReaction == reaction && pose == dummyPose) return;
        dummyPose = pose;
        CombatReaction previous = presentedDummyReaction;
        presentedDummyBreak = broken;
        presentedDummyReaction = reaction;
        string stateName = reaction != CombatReaction.None ? reaction.ToString() : !broken ? "Idle" :
            pose == 2 ? "GuardBreakRecovery" : pose == 1 ? "GuardBrokenIdle" : "HeavyStagger";
        int state = Animator.StringToHash("Base Layer." + stateName);
        if (impactAnimator.HasState(0, state))
            impactAnimator.CrossFadeInFixedTime(state, ReactionBlendSeconds(previous, reaction), 0, 0f);
    }
    [SerializeField, Min(0f)] private float trainingRegenerationPerSecond = 5f;
    private float trainingRegenClock;
    private bool trainingDummy;

    private readonly NetworkVariable<double> receivedUntil = new NetworkVariable<double>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private double offlineReceivedUntil;
    private double ImpactClock => IsSpawned ? NetworkManager.ServerTime.Time : Time.unscaledTimeAsDouble;
    private Animator impactAnimator;
    private PlayerCombat impactCombat;
    private Transform recoilBone;
    private Quaternion recoilOriginal, recoilApplied;
    private bool recoilWritten;
    private float recoilStart = -100f, recoilStrength;
    private Vector3 recoilDirection;
    public float ReceivedImpactRate
    {
        get
        {
            double left = (IsSpawned ? receivedUntil.Value : offlineReceivedUntil) - ImpactClock;
            return left <= 0 ? 1f : Mathf.Lerp(0.035f, 1f, Mathf.SmoothStep(0f, 1f, 1f - Mathf.Clamp01((float)left / 0.035f)));
        }
    }

    public void ReceiveImpact(Vector3 direction, float strength)
    {
        if (!CanModifyHealth()) return;
        double until = ImpactClock + Mathf.Lerp(0.075f, 0.155f, strength);
        if (IsSpawned) { receivedUntil.Value = Math.Max(receivedUntil.Value, until); ReceiveImpactRpc(direction, strength); }
        else { offlineReceivedUntil = Math.Max(offlineReceivedUntil, until); PresentRecoil(direction, strength); }
    }

    [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
    private void ReceiveImpactRpc(Vector3 direction, float strength) => PresentRecoil(direction, strength);

    private void PresentRecoil(Vector3 direction, float strength)
    {
        recoilDirection = direction;
        recoilStrength = strength;
        recoilStart = Time.unscaledTime;
    }

    private void RestoreRecoil()
    {
        if (recoilWritten && recoilBone != null && Quaternion.Angle(recoilBone.localRotation, recoilApplied) < 0.01f)
            recoilBone.localRotation = recoilOriginal;
        recoilWritten = false;
    }

    private void LateUpdate()
    {
        if (recoilBone == null || (impactCombat != null ? impactCombat.ReactionActive : DummyReaction != CombatReaction.None || IsPostureBroken)) return;
        float t = (Time.unscaledTime - recoilStart) / 0.32f;
        if (t < 0f || t >= 1f) return;
        float weight = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t)) * recoilStrength;
        Vector3 axis = Vector3.Cross(Vector3.up, recoilDirection);
        if (axis.sqrMagnitude < 0.001f) return;
        recoilOriginal = recoilBone.localRotation;
        Quaternion world = Quaternion.AngleAxis(18f * weight, axis.normalized) * recoilBone.rotation;
        recoilBone.rotation = world;
        recoilApplied = recoilBone.localRotation;
        recoilWritten = true;
    }

    private void OnDisable()
    {
        ReleasePair();
        shownClock = -1;
        RestoreRecoil();
        if (impactAnimator != null && impactCombat == null) impactAnimator.speed = 1f;
    }

    private void Update()
    {
        RestoreRecoil();
        if (impactAnimator != null && impactCombat == null) impactAnimator.speed = ReceivedImpactRate;
        UpdatePosture();
        UpdateDummyReaction();
        UpdateDebugHealth();
        UpdateVictim();
        if (!InPair) PresentDummyPosture();
        if (!trainingDummy || trainingRegenerationPerSecond <= 0f || !CanModifyHealth()) return;
        if (CurrentHealth >= MaxHealth || (IsDead && dummyReactionRemaining > 0f)) { trainingRegenClock = 0f; return; }
        trainingRegenClock += Time.deltaTime;
        if (trainingRegenClock < 0.2f) return;
        float amount = trainingRegenerationPerSecond * trainingRegenClock;
        trainingRegenClock = 0f;
        SetHealth(CurrentHealth + amount);
    }

    public float MaxHealth => maxHealth;

    public float CurrentHealth =>
        IsSpawned ? networkHealth.Value : offlineHealth;

    public float NormalizedHealth =>
        Mathf.Clamp01(CurrentHealth / Mathf.Max(1f, maxHealth));

    public bool IsDead => CurrentHealth <= 0f;

    public event Action<float, float> HealthChanged;
    public event Action Died;
    public event Action Revived;

    private void Awake()
    {
        offlineHealth = maxHealth;
        impactCombat = GetComponent<PlayerCombat>();
        impactAnimator = GetComponentInChildren<Animator>(true);
        if (impactAnimator != null && impactAnimator.isHuman) recoilBone = impactAnimator.GetBoneTransform(HumanBodyBones.Chest) ?? impactAnimator.GetBoneTransform(HumanBodyBones.Spine);
        trainingDummy = GetComponent<PlayerMovement>() == null && gameObject.name.StartsWith("PF_CombatDummy", StringComparison.Ordinal);
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (IsServer)
        {
            SetPair(-1, Vector3.zero, 1);
            claimant = null;
            networkHealth.Value = maxHealth;
            networkDebugHealthMode.Value = 0;
            SetDummyReaction(CombatReaction.None);
            dummyReactionResistUntil = 0;
            ResetPosture();
        }

        networkHealth.OnValueChanged += OnHealthChanged;

        HealthChanged?.Invoke(CurrentHealth, MaxHealth);
    }

    public override void OnNetworkDespawn()
    {
        ReleasePair();
        localClock = shownClock = -1;
        claimant = null;
        networkHealth.OnValueChanged -= OnHealthChanged;
        offlineHealth = maxHealth;
        offlineDebugHealthMode = CombatDebugHealthMode.Normal;
        debugHealClock = 0f;
        offlineDummyReaction = presentedDummyReaction = CombatReaction.None;
        dummyReactionRemaining = 0f;
        dummyReactionResistUntil = 0;
        offlinePosturePressure = 0f;
        offlinePostureBroken = presentedDummyBreak = false;
        dummyBreakRemaining = 0f;
        postureRecoveryAt = 0;

        base.OnNetworkDespawn();
    }

    private bool CanModifyHealth()
    {
        if (IsSpawned)
            return IsServer;

        NetworkManager manager = NetworkManager.Singleton;

        return manager == null || !manager.IsListening;
    }

    public bool TryApplyDamage(float amount)
    {
        if (!CanModifyHealth() || IsDead || (impactCombat != null && impactCombat.DodgeInvulnerable))
            return false;

        if (float.IsNaN(amount) ||
            float.IsInfinity(amount) ||
            amount <= 0f)
        {
            return false;
        }

        // Accept the hit for feedback, posture and reactions, but do not lose HP.
        if (!DebugGodMode) SetHealth(CurrentHealth - amount);

        return true;
    }

    public bool TryHeal(float amount)
    {
        if (!CanModifyHealth() || IsDead)
            return false;

        if (float.IsNaN(amount) ||
            float.IsInfinity(amount) ||
            amount <= 0f)
        {
            return false;
        }

        if (CurrentHealth >= MaxHealth)
            return false;

        SetHealth(CurrentHealth + amount);

        return true;
    }

    public bool TryRestoreFullHealth()
    {
        if (!CanModifyHealth() || IsDead)
            return false;

        SetHealth(MaxHealth);

        return true;
    }

    public bool TryRevive(float healthFraction = 1f)
    {
        if (!CanModifyHealth() || !IsDead)
            return false;

        if (float.IsNaN(healthFraction) ||
            float.IsInfinity(healthFraction) ||
            healthFraction <= 0f)
        {
            return false;
        }

        float restoredHealth = Mathf.Max(
            1f,
            MaxHealth * Mathf.Clamp01(healthFraction));

        SetHealth(restoredHealth);

        return true;
    }

    private void SetHealth(float value)
    {
        float clampedHealth =
            Mathf.Clamp(value, 0f, MaxHealth);
        if (clampedHealth <= 0f)
        {
#if UNITY_EDITOR || DEBUG
            if (IsPostureBroken) DevConsole.Record("Combat", name + " break ended: death");
#endif
            ResetPosture();
        }

        if (IsSpawned)
        {
            networkHealth.Value = clampedHealth;
        }
        else
        {
            float previousHealth = offlineHealth;

            offlineHealth = clampedHealth;

            OnHealthChanged(
                previousHealth,
                offlineHealth);
        }
    }

    private void OnHealthChanged(
        float previousHealth,
        float newHealth)
    {
#if UNITY_EDITOR || DEBUG
        if (newHealth < previousHealth) DevConsole.Record("Damage", $"{name}  {previousHealth:F1} -> {newHealth:F1}");
#endif
        HealthChanged?.Invoke(newHealth, MaxHealth);

        if (previousHealth > 0f && newHealth <= 0f)
        {
            Died?.Invoke();
        }
        else if (previousHealth <= 0f && newHealth > 0f)
        {
            Revived?.Invoke();
        }
    }
}