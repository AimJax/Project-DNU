using System;
using UnityEngine;
using Unity.Netcode;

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
        if (recoilBone == null) return;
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
        if (!trainingDummy || trainingRegenerationPerSecond <= 0f || !CanModifyHealth()) return;
        if (CurrentHealth >= MaxHealth) { trainingRegenClock = 0f; return; }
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
            networkHealth.Value = maxHealth;

        networkHealth.OnValueChanged += OnHealthChanged;

        HealthChanged?.Invoke(CurrentHealth, MaxHealth);
    }

    public override void OnNetworkDespawn()
    {
        networkHealth.OnValueChanged -= OnHealthChanged;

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

        SetHealth(CurrentHealth - amount);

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