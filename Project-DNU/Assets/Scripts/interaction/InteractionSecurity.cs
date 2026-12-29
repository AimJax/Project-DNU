
using System.Runtime.CompilerServices;
using UnityEngine;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;

[NoAutoStaticsCleanup]
public static class InteractionSecurity
{
    private const double RequestsPerSecond = 12.0;
    private const double BurstCapacity = 6.0;

    private sealed class RequestBudget
    {
        public double tokens = BurstCapacity;

        public double lastUpdate =
            Time.realtimeSinceStartupAsDouble;
    }

    [NoAutoStaticsCleanup]
    private static ConditionalWeakTable<
        NetworkObject, RequestBudget> requestBudgets
        = new();

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        requestBudgets = new();
    }

    public static bool TryValidateSender(
        NetworkManager manager,
        ulong senderID,
        out NetworkObject playerObject)
    {
        playerObject = null;

        if (manager == null ||
            !manager.IsServer ||
            !manager.IsListening ||
            manager.ShutdownInProgress)
            return false;

        if (!manager.ConnectedClients.TryGetValue(
            senderID, out var client))
            return false;

        NetworkObject candidate = client.PlayerObject;

        if (candidate == null ||
            !candidate.IsSpawned ||
            !candidate.gameObject.activeInHierarchy ||
            candidate.OwnerClientId != senderID)
            return false;

        if (candidate.GetComponent<PlayerOwnership>() == null)
            return false;

        if (!ConsumeRequest(candidate))
            return false;

        playerObject = candidate;

        return true;
    }

    private static bool ConsumeRequest(
        NetworkObject player)
    {
        RequestBudget budget =
            requestBudgets.GetValue(
                player,
                _ => new RequestBudget()
            );

        double now =
            Time.realtimeSinceStartupAsDouble;

        double elapsed =
            System.Math.Max(
                0.0,
                now - budget.lastUpdate
            );

        budget.lastUpdate = now;

        budget.tokens = System.Math.Min(
            BurstCapacity,
            budget.tokens +
            elapsed * RequestsPerSecond
        );

        if (budget.tokens < 1.0)
            return false;

        budget.tokens -= 1.0;

        return true;
    }
}
