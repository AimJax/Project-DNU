
using System.Collections.Generic;
using UnityEngine;

public class PlayerInventory : MonoBehaviour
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

    [SerializeField]
    private List<InventorySlot> items = new();

    public IReadOnlyList<InventorySlot> Items => items;

    public bool CanAddItem(ItemData item, int quantity)
    {
        if (item == null || quantity <= 0)
            return false;

        long remaining = quantity;

        int stackLimit = item.stackable
            ? Mathf.Max(1, item.maxStack)
            : 1;

        if (item.stackable)
        {
            foreach (InventorySlot slot in items)
            {
                if (slot.item == item)
                {
                    remaining -= Mathf.Max(
                        0, stackLimit - slot.quantity
                    );
                }
            }
        }

        long freeSlots = Mathf.Max(
            0, maxSlots - items.Count
        );

        return remaining <= freeSlots * stackLimit;
    }

    public bool AddItem(ItemData item, int quantity)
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
                    0, stackLimit - slot.quantity
                );

                int amount = Mathf.Min(
                    space, remaining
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
                remaining, stackLimit
            );

            items.Add(new InventorySlot
            {
                item = item,
                quantity = amount
            });

            remaining -= amount;
        }

        Debug.Log(
            $"Picked up {quantity}x {item.itemName}"
        );

        return true;
    }

    public int GetItemCount(ItemData item)
    {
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
        if (item == null || quantity <= 0)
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
                remaining, slot.quantity
            );

            slot.quantity -= amount;
            remaining -= amount;

            if (slot.quantity <= 0)
                items.RemoveAt(i);

            if (remaining <= 0)
                return true;
        }

        return false;
    }
}
