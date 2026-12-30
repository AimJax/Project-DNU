using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public class PlayerItemUse : NetworkBehaviour
{
    private PlayerInventory inventory;
    private CombatHealth health;
    private PlayerInput playerInput;

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        health = GetComponent<CombatHealth>();
        playerInput = GetComponent<PlayerInput>();
    }

    public bool RequestUse(ulong stackID)
    {
        if (!isActiveAndEnabled ||
            stackID == 0 ||
            inventory == null ||
            health == null ||
            playerInput == null)
            return false;

        if (!PlayerInteraction.CanControlPlayer(playerInput))
            return false;

        if (!InventoryMenuFocus.IsOpen(
            playerInput,
            InventoryMenuFocus.Menu.Inventory))
            return false;

        if (!inventory.TryGetStack(stackID, out var slot))
            return false;

        if (slot.item == null ||
            slot.quantity <= 0 ||
            slot.item.useEffect == ItemUseEffect.None)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned || !IsOwner)
                return false;

            RequestUseRpc(stackID);

            // Request submitted to the server.
            return true;
        }

        if (IsSpawned)
            return false;

        return ExecuteUse(stackID);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Owner
    )]
    private void RequestUseRpc(
        ulong stackID,
        RpcParams rpcParams = default)
    {
        if (!IsServer ||
            !IsSpawned ||
            stackID == 0)
            return;

        ulong senderID =
            rpcParams.Receive.SenderClientId;

        if (!InteractionSecurity.TryValidateSender(
            NetworkManager,
            senderID,
            out NetworkObject senderPlayer))
            return;

        if (senderPlayer != NetworkObject ||
            OwnerClientId != senderID)
            return;

        ExecuteUse(stackID);
    }

    private bool ExecuteUse(ulong stackID)
    {
        if (!isActiveAndEnabled ||
            inventory == null ||
            health == null ||
            stackID == 0)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsServer ||
                !IsSpawned ||
                !inventory.IsSpawned ||
                !health.IsSpawned)
                return false;
        }
        else if (IsSpawned ||
                 inventory.IsSpawned ||
                 health.IsSpawned)
        {
            return false;
        }

        if (!inventory.TryGetStack(
            stackID,
            out var slot))
            return false;

        ItemData item = slot.item;

        if (item == null ||
            slot.quantity <= 0)
            return false;

        switch (item.useEffect)
        {
            case ItemUseEffect.RestoreHealth:
                return UseHealthPotion(
                    stackID,
                    item
                );

            default:
                return false;
        }
    }

    private bool UseHealthPotion(
        ulong stackID,
        ItemData item)
    {
        if (health.IsDead)
        {
            Debug.Log(
                "[DNU Item Use] Cannot use potion while dead."
            );

            return false;
        }

        if (health.CurrentHealth >= health.MaxHealth)
        {
            Debug.Log(
                "[DNU Item Use] Health is already full."
            );

            return false;
        }

        float amount = item.healAmount;

        if (float.IsNaN(amount) ||
            float.IsInfinity(amount) ||
            amount <= 0f)
            return false;

        float previousHealth =
            health.CurrentHealth;

        // Consume exactly one item from the selected stack.
        if (!inventory.RemoveItemFromStack(
            stackID,
            item,
            1))
            return false;

        // Apply server-authoritative healing.
        if (!health.TryHeal(amount))
        {
            // Refund the potion if healing fails.
            if (!inventory.AddItem(item, 1))
            {
                Debug.LogError(
                    "[DNU Item Use] Potion refund failed."
                );
            }

            return false;
        }

        float restoredHealth =
            health.CurrentHealth - previousHealth;

        Debug.Log(
            $"[DNU Item Use] Used {item.itemName}. " +
            $"Restored {restoredHealth:0.##} HP. " +
            $"Health: {health.CurrentHealth:0.##}/" +
            $"{health.MaxHealth:0.##}"
        );

        return true;
    }
}