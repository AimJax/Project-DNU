
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(PlayerInventory))]
public class NetworkChest :
    NetworkBehaviour, IInteractable
{
    [Header("Chest Settings")]
    public string chestName = "Wooden Chest";

    [Min(1)]
    public int maxSlots = 20;

    public float interactionDistance = 2.5f;

    [Header("Starting Loot")]
    public ItemData startingItem;

    [Min(1)]
    public int startingQuantity = 1;

    private PlayerInventory storage;
    private bool initialized;

    public Transform InteractionPoint => transform;

    public PlayerInventory Storage => storage;

    private void Awake()
    {
        storage = GetComponent<PlayerInventory>();
        storage.maxSlots = maxSlots;
    }

    private void InitializeLoot()
    {
        if (initialized)
            return;

        initialized = true;

        if (startingItem != null)
        {
            storage.AddItem(
                startingItem,
                startingQuantity
            );
        }
    }

    public string GetInteractionPrompt()
    {
        return $"Open {chestName}";
    }

    public bool CanInteract(Transform player)
    {
        if (!isActiveAndEnabled || player == null)
            return false;

        if (PlayerInteraction.OnlineSession)
            return false;

        return Vector3.Distance(
            player.position,
            transform.position
        ) <= interactionDistance;
    }

    public void Interact(PlayerInput player)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return;

        if (!CanInteract(player.transform))
            return;

        InitializeLoot();

        ChestUI.Open(player, this);
    }

    public bool TakeItem(
        PlayerInput player,
        ItemData item,
        int quantity)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return false;

        if (!CanInteract(player.transform))
            return false;

        if (item == null || quantity <= 0)
            return false;

        if (storage.GetItemCount(item) < quantity)
            return false;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
        {
            inventory =
                player.gameObject.AddComponent<PlayerInventory>();
        }

        if (!inventory.CanAddItem(item, quantity))
            return false;

        if (!storage.RemoveItem(item, quantity))
            return false;

        if (!inventory.AddItem(item, quantity))
        {
            storage.AddItem(item, quantity);
            return false;
        }

        return true;
    }

    public bool DepositItem(
        PlayerInput player,
        ItemData item,
        int quantity)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return false;

        if (!CanInteract(player.transform))
            return false;

        if (item == null || quantity <= 0)
            return false;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
            return false;

        if (inventory.GetItemCount(item) < quantity)
            return false;

        if (!storage.CanAddItem(item, quantity))
            return false;

        if (!inventory.RemoveItem(item, quantity))
            return false;

        if (!storage.AddItem(item, quantity))
        {
            inventory.AddItem(item, quantity);
            return false;
        }

        return true;
    }
}
