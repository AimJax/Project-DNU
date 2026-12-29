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
public sealed class CombatHealth : NetworkBehaviour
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

    public void CycleDebugHealthMode()
    {
        if ((!Application.isEditor && !Debug.isDebugBuild) || impactCombat == null) return;
        if (IsSpawned)
        {
            if (!IsOwner) return;
            if (IsServer) AdvanceDebugHealthMode();
            else CycleDebugHealthModeRpc();
        }
        else if (CanModifyHealth()) AdvanceDebugHealthMode();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void CycleDebugHealthModeRpc() => AdvanceDebugHealthMode();

    private void AdvanceDebugHealthMode()
    {
        if ((!Application.isEditor && !Debug.isDebugBuild) || impactCombat == null || !CanModifyHealth()) return;
        CombatDebugHealthMode mode = (CombatDebugHealthMode)(((int)DebugHealthMode + 1) % 3);
        if (IsSpawned) networkDebugHealthMode.Value = (byte)mode;
        else offlineDebugHealthMode = mode;
        debugHealClock = 0f;
        if (mode == CombatDebugHealthMode.GodMode)
        {
            if (IsDead) TryRevive();
            else TryRestoreFullHealth();
        }
    }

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
        else if ((wasBroken && !blocked) || (baseDamage >= 40f && IsPostureBroken))
            // A heavy that breaks posture causes an immediate fall. Any clean
            // follow-up hit during an existing break also causes a fall.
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
                if (IsGroundReaction(reaction)) CompletePostureBreak();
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
    [SerializeField, Min(0.1f)] private float dummyBreakSeconds = 31f / 30f;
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
        SetPostureBroken(true);
        dummyBreakRemaining = dummyBreakSeconds;
    }

    public void CompletePostureBreak()
    {
        if (!CanModifyHealth() || !IsPostureBroken) return;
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
            if (impactCombat == null)
            {
                dummyBreakRemaining -= Time.deltaTime * ReceivedImpactRate;
                if (dummyBreakRemaining <= 0f) CompletePostureBreak();
            }
            return;
        }
        if (PosturePressure > 0f && ImpactClock >= postureRecoveryAt)
            SetPosturePressure(PosturePressure - postureRecoveryPerSecond * Time.deltaTime);
    }

    private void PresentDummyPosture()
    {
        if (!trainingDummy || impactAnimator == null) return;
        CombatReaction reaction = DummyReaction;
        bool broken = IsPostureBroken && reaction == CombatReaction.None;
        if (presentedDummyBreak == broken && presentedDummyReaction == reaction) return;
        CombatReaction previous = presentedDummyReaction;
        presentedDummyBreak = broken;
        presentedDummyReaction = reaction;
        string stateName = reaction != CombatReaction.None ? reaction.ToString() : broken ? "HeavyStagger" : "Idle";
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
        PresentDummyPosture();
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
        if (clampedHealth <= 0f) ResetPosture();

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