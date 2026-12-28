
using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using Unity.Collections;

public struct NetworkInventorySlot :
    INetworkSerializable,
    IEquatable<NetworkInventorySlot>
{
    public ulong StackID;
    public FixedString64Bytes ItemID;
    public int Quantity;

    public NetworkInventorySlot(
        ulong stackID,
        string itemID,
        int quantity)
    {
        StackID = stackID;
        ItemID = new FixedString64Bytes(itemID);
        Quantity = quantity;
    }

    public void NetworkSerialize<T>(
        BufferSerializer<T> serializer)
        where T : IReaderWriter
    {
        serializer.SerializeValue(ref StackID);
        serializer.SerializeValue(ref ItemID);
        serializer.SerializeValue(ref Quantity);
    }

    public bool Equals(NetworkInventorySlot other)
    {
        return StackID == other.StackID &&
               ItemID.Equals(other.ItemID) &&
               Quantity == other.Quantity;
    }
}

public class PlayerInventory : NetworkBehaviour
{
    [System.Serializable]
    public class InventorySlot
    {
        public ItemData item;
        public int quantity;

        [NonSerialized]
        public ulong stackID;
    }

    [Header("Inventory Settings")]
    [Min(1)]
    public int maxSlots = 20;

    [Header("Item Database")]
    [SerializeField]
    private List<ItemData> itemCatalog = new();

    [SerializeField]
    private List<InventorySlot> items = new();

    private readonly Dictionary<string, ItemData>
        itemRegistry = new(StringComparer.Ordinal);

    private NetworkList<NetworkInventorySlot> privateItems =
        new NetworkList<NetworkInventorySlot>(
            null,
            NetworkVariableReadPermission.Owner,
            NetworkVariableWritePermission.Server
        );

    private NetworkList<NetworkInventorySlot> sharedItems =
        new NetworkList<NetworkInventorySlot>(
            null,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    private bool isSharedInventory;
    private bool suppressNetworkCallback;
    private ulong nextStackID = 1;

    private NetworkList<NetworkInventorySlot> ActiveNetworkList =>
        isSharedInventory ? sharedItems : privateItems;

    private bool CanReadInventory =>
        !IsSpawned ||
        IsServer ||
        IsOwner ||
        isSharedInventory;

    public IReadOnlyList<InventorySlot> Items =>
        CanReadInventory
            ? (IReadOnlyList<InventorySlot>)items
            : Array.Empty<InventorySlot>();

    private bool CanModifyInventory =>
        !IsSpawned || IsServer;

    private void Awake()
    {
        isSharedInventory =
            GetComponent<NetworkChest>() != null;

        BuildItemRegistry();
        EnsureStackIDs();
    }

    private void BuildItemRegistry()
    {
        itemRegistry.Clear();

        foreach (ItemData entry in itemCatalog)
        {
            if (entry == null)
                continue;

            if (string.IsNullOrWhiteSpace(entry.itemID))
                continue;

            if (!itemRegistry.ContainsKey(entry.itemID))
            {
                itemRegistry.Add(entry.itemID, entry);
            }
        }
    }

    private ItemData FindItem(string itemID)
    {
        if (string.IsNullOrWhiteSpace(itemID))
            return null;

        return itemRegistry.TryGetValue(
            itemID,
            out ItemData item
        ) ? item : null;
    }

    private ulong AllocateStackID()
    {
        return nextStackID++;
    }

    private void EnsureStackIDs()
    {
        foreach (InventorySlot slot in items)
        {
            if (slot == null)
                continue;

            if (slot.stackID >= nextStackID)
                nextStackID = slot.stackID + 1;
        }

        foreach (InventorySlot slot in items)
        {
            if (slot == null)
                continue;

            if (slot.stackID == 0)
                slot.stackID = AllocateStackID();
        }
    }

    public override void OnNetworkSpawn()
    {
        isSharedInventory =
            GetComponent<NetworkChest>() != null;

        ActiveNetworkList.OnListChanged +=
            OnNetworkListChanged;

        if (!CanReadInventory)
        {
            items.Clear();
            return;
        }

        if (IsServer &&
            ActiveNetworkList.Count == 0 &&
            items.Count > 0)
        {
            EnsureStackIDs();
            SyncToNetworkList();
        }
        else
        {
            RebuildFromNetworkList();
        }
    }

    public override void OnNetworkDespawn()
    {
        ActiveNetworkList.OnListChanged -=
            OnNetworkListChanged;

        if (!IsServer && !isSharedInventory)
        {
            items.Clear();
        }
    }

    public override void OnGainedOwnership()
    {
        if (IsSpawned && !isSharedInventory)
        {
            RebuildFromNetworkList();
        }
    }

    public override void OnLostOwnership()
    {
        if (!IsServer && !isSharedInventory)
        {
            items.Clear();
        }
    }

    private void OnNetworkListChanged(
        NetworkListEvent<NetworkInventorySlot> change)
    {
        if (suppressNetworkCallback)
            return;

        if (!CanReadInventory)
        {
            items.Clear();
            return;
        }

        RebuildFromNetworkList();
    }

    private void RebuildFromNetworkList()
    {
        if (!IsSpawned)
            return;

        items.Clear();

        if (!CanReadInventory)
            return;

        foreach (NetworkInventorySlot slot
                 in ActiveNetworkList)
        {
            ItemData item =
                FindItem(slot.ItemID.ToString());

            if (item == null)
            {
                Debug.LogError(
                    "[DNU Inventory] Missing ItemData: " +
                    slot.ItemID
                );

                continue;
            }

            if (slot.Quantity <= 0 ||
                slot.StackID == 0)
                continue;

            items.Add(new InventorySlot
            {
                item = item,
                quantity = slot.Quantity,
                stackID = slot.StackID
            });

            if (slot.StackID >= nextStackID)
                nextStackID = slot.StackID + 1;
        }
    }

    private void SyncToNetworkList()
    {
        if (!IsSpawned || !IsServer)
            return;

        EnsureStackIDs();

        NetworkList<NetworkInventorySlot> targetList =
            ActiveNetworkList;

        suppressNetworkCallback = true;

        try
        {
            int networkIndex = 0;

            foreach (InventorySlot slot in items)
            {
                if (slot == null ||
                    slot.item == null ||
                    string.IsNullOrWhiteSpace(
                        slot.item.itemID) ||
                    slot.quantity <= 0)
                    continue;

                NetworkInventorySlot updatedSlot =
                    new NetworkInventorySlot(
                        slot.stackID,
                        slot.item.itemID,
                        slot.quantity
                    );

                if (networkIndex < targetList.Count)
                {
                    if (!targetList[networkIndex]
                        .Equals(updatedSlot))
                    {
                        targetList[networkIndex] =
                            updatedSlot;
                    }
                }
                else
                {
                    targetList.Add(updatedSlot);
                }

                networkIndex++;
            }

            while (targetList.Count > networkIndex)
            {
                targetList.RemoveAt(
                    targetList.Count - 1
                );
            }
        }
        finally
        {
            suppressNetworkCallback = false;
        }
    }

    public bool CanAddItem(
        ItemData item,
        int quantity)
    {
        if (!CanModifyInventory ||
            item == null ||
            quantity <= 0)
            return false;

        long remaining = quantity;

        int stackLimit = item.stackable
            ? Mathf.Max(1, item.maxStack)
            : 1;

        if (item.stackable)
        {
            foreach (InventorySlot slot in items)
            {
                if (slot == null ||
                    slot.item != item)
                    continue;

                remaining -= Mathf.Max(
                    0,
                    stackLimit - slot.quantity
                );
            }
        }

        long freeSlots = Mathf.Max(
            0,
            maxSlots - items.Count
        );

        return remaining <= freeSlots * stackLimit;
    }

    public bool AddItem(
        ItemData item,
        int quantity)
    {
        if (!CanAddItem(item, quantity))
            return false;

        if (IsSpawned &&
            string.IsNullOrWhiteSpace(item.itemID))
        {
            Debug.LogError(
                "[DNU Inventory] Networked items require an Item ID."
            );

            return false;
        }

        int remaining = quantity;

        int stackLimit = item.stackable
            ? Mathf.Max(1, item.maxStack)
            : 1;

        if (item.stackable)
        {
            foreach (InventorySlot slot in items)
            {
                if (slot == null ||
                    slot.item != item)
                    continue;

                int space = Mathf.Max(
                    0,
                    stackLimit - slot.quantity
                );

                int amount = Mathf.Min(
                    space,
                    remaining
                );

                slot.quantity += amount;
                remaining -= amount;

                if (remaining <= 0)
                    break;
            }
        }

        while (remaining > 0)
        {
            int amount = Mathf.Min(
                remaining,
                stackLimit
            );

            items.Add(new InventorySlot
            {
                item = item,
                quantity = amount,
                stackID = AllocateStackID()
            });

            remaining -= amount;
        }

        SyncToNetworkList();

        Debug.Log(
            $"[DNU Inventory] Added {quantity}x {item.itemName}"
        );

        return true;
    }

    public int GetItemCount(ItemData item)
    {
        if (!CanReadInventory ||
            item == null)
            return 0;

        int total = 0;

        foreach (InventorySlot slot in items)
        {
            if (slot != null &&
                slot.item == item)
            {
                total += slot.quantity;
            }
        }

        return total;
    }

    public bool TryGetStack(
        ulong stackID,
        out InventorySlot result)
    {
        result = null;

        if (!CanReadInventory ||
            stackID == 0)
            return false;

        foreach (InventorySlot slot in items)
        {
            if (slot == null ||
                slot.stackID != stackID)
                continue;

            if (slot.item == null ||
                slot.quantity <= 0)
                return false;

            result = slot;
            return true;
        }

        return false;
    }

    public bool RemoveItemFromStack(
        ulong stackID,
        ItemData item,
        int quantity)
    {
        if (!CanModifyInventory ||
            stackID == 0 ||
            item == null ||
            quantity <= 0)
            return false;

        for (int i = 0; i < items.Count; i++)
        {
            InventorySlot slot = items[i];

            if (slot == null ||
                slot.stackID != stackID)
                continue;

            if (slot.item != item ||
                slot.quantity < quantity)
                return false;

            slot.quantity -= quantity;

            if (slot.quantity == 0)
                items.RemoveAt(i);

            SyncToNetworkList();

            Debug.Log(
                $"[DNU Inventory] Removed " +
                $"{quantity}x {item.itemName} " +
                $"from stack {stackID}"
            );

            return true;
        }

        return false;
    }

    public bool RemoveItem(
        ItemData item,
        int quantity)
    {
        if (!CanModifyInventory ||
            item == null ||
            quantity <= 0)
            return false;

        if (GetItemCount(item) < quantity)
            return false;

        int remaining = quantity;

        for (int i = items.Count - 1; i >= 0; i--)
        {
            InventorySlot slot = items[i];

            if (slot == null ||
                slot.item != item)
                continue;

            int amount = Mathf.Min(
                remaining,
                slot.quantity
            );

            slot.quantity -= amount;
            remaining -= amount;

            if (slot.quantity <= 0)
                items.RemoveAt(i);

            if (remaining <= 0)
                break;
        }

        SyncToNetworkList();

        Debug.Log(
            $"[DNU Inventory] Removed {quantity}x {item.itemName}"
        );

        return true;
    }
}
