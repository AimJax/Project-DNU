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

    private void Update()
    {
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
        if (!CanModifyHealth() || IsDead)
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