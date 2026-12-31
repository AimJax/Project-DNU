
using UnityEngine;
using Unity.Netcode;
using Unity.Collections;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(PlayerInventory))]
public class PlayerEquipment : NetworkBehaviour
{
    [Header("Equipment Catalog")]
    [SerializeField]
    private ItemData[] equipmentCatalog;

    private PlayerInventory inventory;
    private PlayerInput playerInput;
    private CombatHealth health;

    private FixedString64Bytes localMainHand;
    private FixedString64Bytes localOffHand;

    private NetworkVariable<FixedString64Bytes>
        networkMainHand = new(
            default,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    private NetworkVariable<FixedString64Bytes>
        networkOffHand = new(
            default,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        playerInput = GetComponent<PlayerInput>();
        health = GetComponent<CombatHealth>();
    }

    private bool IsValidSlot(EquipmentSlot slot)
    {
        return slot == EquipmentSlot.MainHand ||
               slot == EquipmentSlot.OffHand;
    }

    private FixedString64Bytes GetSlotID(
        EquipmentSlot slot)
    {
        switch (slot)
        {
            case EquipmentSlot.MainHand:
                return IsSpawned
                    ? networkMainHand.Value
                    : localMainHand;

            case EquipmentSlot.OffHand:
                return IsSpawned
                    ? networkOffHand.Value
                    : localOffHand;

            default:
                return default;
        }
    }

    private void SetSlotID(
        EquipmentSlot slot,
        FixedString64Bytes itemID)
    {
        if (slot == EquipmentSlot.MainHand)
        {
            if (IsSpawned)
                networkMainHand.Value = itemID;
            else
                localMainHand = itemID;
        }
        else if (slot == EquipmentSlot.OffHand)
        {
            if (IsSpawned)
                networkOffHand.Value = itemID;
            else
                localOffHand = itemID;
        }
    }

    private ItemData FindEquipment(string itemID)
    {
        if (string.IsNullOrWhiteSpace(itemID) ||
            equipmentCatalog == null)
            return null;

        ItemData result = null;

        foreach (ItemData item in equipmentCatalog)
        {
            if (item == null ||
                item.itemID != itemID)
                continue;

            if (result != null)
                return null;

            result = item;
        }

        return result;
    }

    public ItemData GetEquippedItem(
        EquipmentSlot slot)
    {
        return FindEquipment(
            GetSlotID(slot).ToString()
        );
    }

    private bool CanRequest()
    {
        return isActiveAndEnabled &&
               inventory != null &&
               playerInput != null &&
               (health == null || !health.IsDead) &&
               PlayerInteraction.CanControlPlayer(
                   playerInput) &&
               InventoryMenuFocus.IsOpen(
                   playerInput,
                   InventoryMenuFocus.Menu.Inventory);
    }

    private bool CanModifyEquipment()
    {
        if (!isActiveAndEnabled ||
            inventory == null ||
            (health != null && health.IsDead))
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            return IsSpawned &&
                   IsServer &&
                   inventory.IsSpawned;
        }

        return !IsSpawned &&
               !inventory.IsSpawned;
    }

    public bool RequestEquip(ulong stackID)
    {
        if (!CanRequest() || stackID == 0)
            return false;

        if (!inventory.TryGetStack(
            stackID, out var entry))
            return false;

        if (entry.item == null ||
            entry.item.category != ItemCategory.Equipment)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned || !IsOwner)
                return false;

            EquipRpc(stackID);
            return true;
        }

        return ExecuteEquip(stackID);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Owner)]
    private void EquipRpc(
        ulong stackID,
        RpcParams rpcParams = default)
    {
        if (!ValidateSender(
            rpcParams.Receive.SenderClientId))
            return;

        ExecuteEquip(stackID);
    }

    private bool ExecuteEquip(ulong stackID)
    {
        if (!CanModifyEquipment() ||
            !inventory.TryGetStack(
                stackID, out var entry))
            return false;

        ItemData item = entry.item;

        if (item == null ||
            item.category != ItemCategory.Equipment ||
            item.stackable ||
            entry.quantity != 1 ||
            !IsValidSlot(item.equipmentSlot))
            return false;

        if (FindEquipment(item.itemID) != item)
            return false;

        if (System.Text.Encoding.UTF8.GetByteCount(
            item.itemID) > 61)
            return false;

        EquipmentSlot slot = item.equipmentSlot;

        if (GetSlotID(slot).Length != 0)
        {
            Debug.Log(
                "[DNU Equipment] Slot already occupied."
            );
            return false;
        }

        FixedString64Bytes itemID =
            new FixedString64Bytes(item.itemID);

        if (!inventory.RemoveItemFromStack(
            stackID, item, 1))
            return false;

        SetSlotID(slot, itemID);

        Debug.Log(
            $"[DNU Equipment] Equipped {item.itemName}"
        );

        return true;
    }

    public bool RequestUnequip(EquipmentSlot slot)
    {
        if (!CanRequest() || !IsValidSlot(slot))
            return false;

        FixedString64Bytes expectedID = GetSlotID(slot);

        if (expectedID.Length == 0)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned || !IsOwner)
                return false;

            UnequipRpc((byte)slot, expectedID);
            return true;
        }

        return ExecuteUnequip(slot, expectedID);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Owner)]
    private void UnequipRpc(
        byte slot,
        FixedString64Bytes expectedID,
        RpcParams rpcParams = default)
    {
        if (!ValidateSender(
            rpcParams.Receive.SenderClientId))
            return;

        ExecuteUnequip(
            (EquipmentSlot)slot,
            expectedID
        );
    }

    private bool ExecuteUnequip(
        EquipmentSlot slot,
        FixedString64Bytes expectedID)
    {
        if (!CanModifyEquipment() ||
            !IsValidSlot(slot))
            return false;

        FixedString64Bytes currentID = GetSlotID(slot);

        if (currentID.Length == 0 ||
            !currentID.Equals(expectedID))
            return false;

        ItemData item = FindEquipment(
            currentID.ToString()
        );

        if (item == null ||
            item.category != ItemCategory.Equipment ||
            item.equipmentSlot != slot)
            return false;

        if (!inventory.CanAddItem(item, 1))
        {
            Debug.Log(
                "[DNU Equipment] Inventory is full."
            );
            return false;
        }

        if (!inventory.AddItem(item, 1))
            return false;

        SetSlotID(slot, default);

        Debug.Log(
            $"[DNU Equipment] Unequipped {item.itemName}"
        );

        return true;
    }

    private bool ValidateSender(ulong senderID)
    {
        if (!IsServer || !IsSpawned)
            return false;

        if (!InteractionSecurity.TryValidateSender(
            NetworkManager,
            senderID,
            out NetworkObject senderPlayer))
            return false;

        return senderPlayer == NetworkObject &&
               OwnerClientId == senderID;
    }
}
