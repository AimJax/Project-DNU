using UnityEngine;

public enum ItemCategory
{
    Miscellaneous,
    Consumable,
    Equipment,
    Material,
    Quest
}

public enum EquipmentSlot
{
    None,
    MainHand,
    OffHand
}

public enum ItemUseEffect
{
    None,
    RestoreHealth
}

[CreateAssetMenu(
    fileName = "NewItem",
    menuName = "DNU/Items/Item Data")]
public class ItemData : ScriptableObject
{
    [Header("Identity")]
    public string itemID;
    public string itemName;

    [TextArea(2, 5)]
    public string description;

    [Header("Classification")]
    public ItemCategory category =
        ItemCategory.Miscellaneous;

    [Header("Visual")]
    public Sprite icon;
    public GameObject worldPrefab;
    public GameObject equippedPrefab;

    [Header("Inventory")]
    public bool stackable = true;

    [Min(1)]
    public int maxStack = 99;

    [Header("Economy")]
    [Min(0)]
    public int baseValue = 0;

    [Header("Item Use")]
    public ItemUseEffect useEffect =
        ItemUseEffect.None;

    [Min(0f)]
    public float healAmount = 25f;

    [Header("Equipment")]
    public EquipmentSlot equipmentSlot =
        EquipmentSlot.None;

    public bool twoHanded = false;

    [Header("Item Stats")]
    [Min(0f)]
    public float weight = 0f;

    [Min(0)]
    public int maxDurability = 0;
}