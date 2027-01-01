using System;
using System.Collections.Generic;
using System.Text;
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
    [Serializable]
    public class InventorySlot
    {
        public ItemData item;
        public int quantity;

        [NonSerialized]
        public ulong stackID;
    }

#if UNITY_EDITOR || DEBUG
    internal IReadOnlyList<ItemData> DebugCatalog => itemCatalog;
#endif

    [Header("Inventory Settings")]
    [Min(1)]
    public int maxSlots = 20;

    [Header("Item Database")]
    [SerializeField]
    private List<ItemData> itemCatalog = new();

    [SerializeField]
    private List<InventorySlot> items = new();

    private const int MaxItemIDBytes = 61;

    private readonly UTF8Encoding strictUTF8 =
        new UTF8Encoding(false, true);

    private readonly Dictionary<string, ItemData>
        itemRegistry = new(StringComparer.Ordinal);

    private readonly HashSet<string>
        duplicateIDs = new(StringComparer.Ordinal);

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
    private bool networkDataInvalid;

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
        (!IsSpawned || IsServer) &&
        !networkDataInvalid;

    private void Awake()
    {
        isSharedInventory =
            GetComponent<NetworkChest>() != null;

        BuildItemRegistry();
        EnsureStackIDs();
        ValidateStoredItems();
    }

    private bool IsValidItemID(string itemID)
    {
        if (string.IsNullOrWhiteSpace(itemID))
            return false;

        if (itemID != itemID.Trim())
            return false;

        if (itemID.IndexOf('\0') >= 0)
            return false;

        try
        {
            return strictUTF8.GetByteCount(itemID)
                <= MaxItemIDBytes;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    private void BuildItemRegistry()
    {
        itemRegistry.Clear();
        duplicateIDs.Clear();

        foreach (ItemData entry in itemCatalog)
        {
            if (entry == null)
            {
                Debug.LogWarning(
                    "[DNU Inventory] Null catalog entry.",
                    this
                );

                continue;
            }

            if (!IsValidItemID(entry.itemID))
            {
                Debug.LogError(
                    $"[DNU Inventory] Invalid Item ID: {entry.itemName}",
                    this
                );

                continue;
            }

            string id = entry.itemID;

            if (duplicateIDs.Contains(id))
                continue;

            if (itemRegistry.ContainsKey(id))
            {
                itemRegistry.Remove(id);
                duplicateIDs.Add(id);

                Debug.LogError(
                    $"[DNU Inventory] Duplicate Item ID: {id}",
                    this
                );

                continue;
            }

            itemRegistry.Add(id, entry);
        }
    }

    private ItemData FindItem(string itemID)
    {
        if (!IsValidItemID(itemID))
            return null;

        if (!itemRegistry.TryGetValue(
            itemID, out ItemData item))
            return null;

        if (item == null || item.itemID != itemID)
            return null;

        return item;
    }

    private bool IsRegisteredItem(ItemData item)
    {
        if (item == null)
            return false;

        if (!IsValidItemID(item.itemID))
            return false;

        return FindItem(item.itemID) == item;
    }

    private bool ValidateItem(ItemData item)
    {
        if (item == null)
        {
            Debug.LogWarning(
                "[DNU Inventory] ItemData is null.",
                this
            );

            return false;
        }

        if (!IsValidItemID(item.itemID))
        {
            Debug.LogWarning(
                $"[DNU Inventory] Rejected invalid Item ID: {item.itemName}",
                this
            );

            return false;
        }

        if (duplicateIDs.Contains(item.itemID))
        {
            Debug.LogWarning(
                $"[DNU Inventory] Rejected duplicate Item ID: {item.itemID}",
                this
            );

            return false;
        }

        if (!IsRegisteredItem(item))
        {
            Debug.LogWarning(
                $"[DNU Inventory] Item is not registered: {item.itemID}",
                this
            );

            return false;
        }

        return true;
    }

    private bool ValidateStoredItems()
    {
        foreach (InventorySlot slot in items)
        {
            if (slot == null ||
                slot.quantity <= 0 ||
                slot.stackID == 0)
            {
                Debug.LogError(
                    "[DNU Inventory] Invalid inventory slot.",
                    this
                );

                return false;
            }

            if (!ValidateItem(slot.item))
                return false;
        }

        return true;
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

        networkDataInvalid = false;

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

            if (!ValidateStoredItems())
            {
                Debug.LogError(
                    "[DNU Inventory] Initial sync blocked.",
                    this
                );

                return;
            }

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
            items.Clear();
    }

    public override void OnGainedOwnership()
    {
        if (IsSpawned && !isSharedInventory)
            RebuildFromNetworkList();
    }

    public override void OnLostOwnership()
    {
        if (!IsServer && !isSharedInventory)
            items.Clear();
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
        networkDataInvalid = false;

        if (!CanReadInventory)
            return;

        foreach (NetworkInventorySlot slot
                 in ActiveNetworkList)
        {
            ItemData item =
                FindItem(slot.ItemID.ToString());

            if (item == null ||
                slot.Quantity <= 0 ||
                slot.StackID == 0)
            {
                networkDataInvalid = true;

                Debug.LogError(
                    "[DNU Inventory] Invalid network slot: " +
                    slot.ItemID,
                    this
                );

                continue;
            }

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
        if (!IsSpawned ||
            !IsServer ||
            networkDataInvalid)
            return;

        EnsureStackIDs();

        if (!ValidateStoredItems())
            return;

        NetworkList<NetworkInventorySlot> targetList =
            ActiveNetworkList;

        suppressNetworkCallback = true;

        try
        {
            int networkIndex = 0;

            foreach (InventorySlot slot in items)
            {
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
        if (!CanModifyInventory || quantity <= 0)
            return false;

        if (!ValidateItem(item))
            return false;

        if (!ValidateStoredItems())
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

    public bool AddItem(
        ItemData item,
        int quantity)
    {
        if (!CanAddItem(item, quantity))
            return false;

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
            !IsRegisteredItem(item))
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

        if (!CanReadInventory || stackID == 0)
            return false;

        foreach (InventorySlot slot in items)
        {
            if (slot == null ||
                slot.stackID != stackID)
                continue;

            if (!IsRegisteredItem(slot.item) ||
                slot.quantity <= 0)
                return false;

            result = slot;
            return true;
        }

        return false;
    }

    // NORMAL EQUIPMENT SWAP
    internal bool TrySwapEquipmentStack(
        ulong stackID,
        ItemData expectedItem,
        ItemData replacementItem)
    {
        if (replacementItem == null)
            return false;

        return TryExchangeEquipmentStack(
            stackID,
            expectedItem,
            replacementItem,
            null
        );
    }

    // TWO-HANDED EQUIPMENT TRANSACTION
    internal bool TryExchangeEquipmentStack(
        ulong stackID,
        ItemData expectedItem,
        ItemData previousInSlot,
        ItemData displacedOffHand)
    {
        if (!CanModifyInventory ||
            isSharedInventory ||
            stackID == 0)
            return false;

        if (!ValidateStoredItems())
            return false;

        if (!IsValidEquipment(expectedItem))
            return false;

        if (previousInSlot != null)
        {
            if (!IsValidEquipment(previousInSlot) ||
                previousInSlot.equipmentSlot !=
                expectedItem.equipmentSlot)
                return false;
        }

        if (displacedOffHand != null)
        {
            if (!expectedItem.twoHanded ||
                expectedItem.equipmentSlot != EquipmentSlot.MainHand)
                return false;

            if (!IsValidEquipment(displacedOffHand) ||
                displacedOffHand.twoHanded ||
                displacedOffHand.equipmentSlot != EquipmentSlot.OffHand)
                return false;
        }

        int returnedItems = 0;

        if (previousInSlot != null)
            returnedItems++;

        if (displacedOffHand != null)
            returnedItems++;

        int requiredSlots =
            items.Count - 1 + returnedItems;

        if (requiredSlots > maxSlots)
        {
            Debug.Log(
                "[DNU Equipment] Not enough inventory space."
            );

            return false;
        }

        int selectedIndex = -1;

        for (int i = 0; i < items.Count; i++)
        {
            InventorySlot slot = items[i];

            if (slot.stackID != stackID)
                continue;

            if (slot.item != expectedItem ||
                slot.quantity != 1)
                return false;

            selectedIndex = i;
            break;
        }

        if (selectedIndex < 0)
            return false;

        // All validation completed before changing inventory.
        items.RemoveAt(selectedIndex);

        int insertIndex = selectedIndex;

        if (previousInSlot != null)
        {
            items.Insert(
                insertIndex,
                new InventorySlot
                {
                    item = previousInSlot,
                    quantity = 1,
                    stackID = AllocateStackID()
                }
            );

            insertIndex++;
        }

        if (displacedOffHand != null)
        {
            items.Insert(
                insertIndex,
                new InventorySlot
                {
                    item = displacedOffHand,
                    quantity = 1,
                    stackID = AllocateStackID()
                }
            );
        }

        SyncToNetworkList();

        return true;
    }

    private bool IsValidEquipment(ItemData item)
    {
        if (!ValidateItem(item))
            return false;

        if (item.category != ItemCategory.Equipment ||
            item.stackable)
            return false;

        if (item.equipmentSlot != EquipmentSlot.MainHand &&
            item.equipmentSlot != EquipmentSlot.OffHand)
            return false;

        if (item.twoHanded &&
            item.equipmentSlot != EquipmentSlot.MainHand)
            return false;

        return true;
    }

    public bool RemoveItemFromStack(
        ulong stackID,
        ItemData item,
        int quantity)
    {
        if (!CanModifyInventory ||
            stackID == 0 ||
            quantity <= 0)
            return false;

        if (!ValidateItem(item) ||
            !ValidateStoredItems())
            return false;

        for (int i = 0; i < items.Count; i++)
        {
            InventorySlot slot = items[i];

            if (slot.stackID != stackID)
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
            quantity <= 0)
            return false;

        if (!ValidateItem(item) ||
            !ValidateStoredItems())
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