
using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using Unity.Collections;

public struct NetworkInventorySlot :
    INetworkSerializable,
    IEquatable<NetworkInventorySlot>
{
    public FixedString64Bytes ItemID;
    public int Quantity;

    public NetworkInventorySlot(string itemID, int quantity)
    {
        ItemID = new FixedString64Bytes(itemID);
        Quantity = quantity;
    }

    public void NetworkSerialize<T>(
        BufferSerializer<T> serializer)
        where T : IReaderWriter
    {
        serializer.SerializeValue(ref ItemID);
        serializer.SerializeValue(ref Quantity);
    }

    public bool Equals(NetworkInventorySlot other)
    {
        return ItemID.Equals(other.ItemID) &&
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
    }

    [Header("Inventory Settings")]
    [Min(1)]
    public int maxSlots = 20;

    [Header("Item Database")]
    [SerializeField]
    private List<ItemData> itemCatalog = new();

    [SerializeField]
    private List<InventorySlot> items = new();

    private NetworkList<NetworkInventorySlot> networkItems =
        new NetworkList<NetworkInventorySlot>(
            null,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    private bool suppressNetworkCallback;

    public IReadOnlyList<InventorySlot> Items => items;

    private bool CanModifyInventory =>
        !IsSpawned || IsServer;

    public override void OnNetworkSpawn()
    {
        networkItems.OnListChanged += OnNetworkListChanged;

        if (IsServer &&
            networkItems.Count == 0 &&
            items.Count > 0)
        {
            SyncToNetworkList();
        }
        else
        {
            RebuildFromNetworkList();
        }
    }

    public override void OnNetworkDespawn()
    {
        networkItems.OnListChanged -= OnNetworkListChanged;
    }

    private ItemData FindItem(string itemID)
    {
        if (string.IsNullOrWhiteSpace(itemID))
            return null;

        foreach (ItemData entry in itemCatalog)
        {
            if (entry != null && entry.itemID == itemID)
                return entry;
        }

        return null;
    }

    private void OnNetworkListChanged(
        NetworkListEvent<NetworkInventorySlot> change)
    {
        if (suppressNetworkCallback)
            return;

        RebuildFromNetworkList();
    }

    private void RebuildFromNetworkList()
    {
        if (!IsSpawned)
            return;

        items.Clear();

        foreach (NetworkInventorySlot slot in networkItems)
        {
            ItemData item = FindItem(slot.ItemID.ToString());

            if (item == null)
            {
                Debug.LogError(
                    "[DNU Inventory] Missing ItemData: " +
                    slot.ItemID
                );

                continue;
            }

            if (slot.Quantity <= 0)
                continue;

            items.Add(new InventorySlot
            {
                item = item,
                quantity = slot.Quantity
            });
        }
    }

    private void SyncToNetworkList()
    {
        if (!IsSpawned || !IsServer)
            return;

        suppressNetworkCallback = true;

        try
        {
            int networkIndex = 0;

            foreach (InventorySlot slot in items)
            {
                if (slot.item == null ||
                    string.IsNullOrWhiteSpace(slot.item.itemID) ||
                    slot.quantity <= 0)
                    continue;

                NetworkInventorySlot updatedSlot =
                    new NetworkInventorySlot(
                        slot.item.itemID,
                        slot.quantity
                    );

                if (networkIndex < networkItems.Count)
                {
                    if (!networkItems[networkIndex]
                        .Equals(updatedSlot))
                    {
                        networkItems[networkIndex] =
                            updatedSlot;
                    }
                }
                else
                {
                    networkItems.Add(updatedSlot);
                }

                networkIndex++;
            }

            while (networkItems.Count > networkIndex)
            {
                networkItems.RemoveAt(
                    networkItems.Count - 1
                );
            }
        }
        finally
        {
            suppressNetworkCallback = false;
        }
    }

    public bool CanAddItem(ItemData item, int quantity)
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
                if (slot.item != item)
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

    public bool AddItem(ItemData item, int quantity)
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
                if (slot.item != item)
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
                quantity = amount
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
        if (item == null)
            return 0;

        int total = 0;

        foreach (InventorySlot slot in items)
        {
            if (slot.item == item)
                total += slot.quantity;
        }

        return total;
    }

    public bool RemoveItem(ItemData item, int quantity)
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

            if (slot.item != item)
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
