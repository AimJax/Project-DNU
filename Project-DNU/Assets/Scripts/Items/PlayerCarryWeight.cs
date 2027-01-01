using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerInventory))]
[RequireComponent(typeof(PlayerEquipment))]
public class PlayerCarryWeight : MonoBehaviour
{
    [Header("Runtime Weight")]
    [SerializeField] private float inventoryWeight;
    [SerializeField] private float equipmentWeight;
    [SerializeField] private float totalWeight;

    private PlayerInventory inventory;
    private PlayerEquipment equipment;

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        equipment = GetComponent<PlayerEquipment>();
    }

    private void LateUpdate()
    {
        TryGetWeights(
            out inventoryWeight,
            out equipmentWeight
        );

        totalWeight = inventoryWeight + equipmentWeight;
    }

    public bool TryGetWeights(
        out float inventoryTotal,
        out float equipmentTotal)
    {
        inventoryTotal = 0f;
        equipmentTotal = 0f;

        if (inventory == null || equipment == null)
            return false;

        // Private inventory is only available
        // to the owning player and server.
        if (inventory.IsSpawned &&
            !inventory.IsServer &&
            !inventory.IsOwner)
            return false;

        foreach (var slot in inventory.Items)
        {
            if (slot == null ||
                slot.item == null ||
                slot.quantity <= 0)
                continue;

            inventoryTotal +=
                GetItemWeight(slot.item) * slot.quantity;
        }

        ItemData mainHand =
            equipment.GetEquippedItem(
                EquipmentSlot.MainHand
            );

        ItemData offHand =
            equipment.GetEquippedItem(
                EquipmentSlot.OffHand
            );

        equipmentTotal += GetItemWeight(mainHand);
        equipmentTotal += GetItemWeight(offHand);

        return true;
    }

    public float GetTotalWeight()
    {
        TryGetWeights(
            out float inventoryTotal,
            out float equipmentTotal
        );

        return inventoryTotal + equipmentTotal;
    }

    private float GetItemWeight(ItemData item)
    {
        if (item == null ||
            float.IsNaN(item.weight) ||
            float.IsInfinity(item.weight))
            return 0f;

        return Mathf.Max(0f, item.weight);
    }

    private void OnDisable()
    {
        inventoryWeight = 0f;
        equipmentWeight = 0f;
        totalWeight = 0f;
    }
}