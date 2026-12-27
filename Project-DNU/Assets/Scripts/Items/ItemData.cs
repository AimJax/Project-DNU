
using UnityEngine;

[CreateAssetMenu(
    fileName = "NewItem",
    menuName = "DNU/Items/Item Data"
)]
public class ItemData : ScriptableObject
{
    [Header("Identity")]
    public string itemID;
    public string itemName;

    [TextArea(2, 5)]
    public string description;

    [Header("Visual")]
    public Sprite icon;
    public GameObject worldPrefab;

    [Header("Inventory")]
    public bool stackable = true;

    [Min(1)]
    public int maxStack = 99;

    [Header("Economy")]
    [Min(0)]
    public int baseValue = 0;
}
