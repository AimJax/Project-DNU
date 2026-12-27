
using UnityEngine;
using Unity.Netcode;
using Unity.Collections;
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

    protected override void OnNetworkPostSpawn()
    {
        if (IsServer)
        {
            InitializeLoot();
        }
    }

    private void InitializeLoot()
    {
        if (initialized)
            return;

        if (PlayerInteraction.OnlineSession &&
            (!IsSpawned || !IsServer))
            return;

        initialized = true;

        if (startingItem != null &&
            startingQuantity > 0)
        {
            if (!storage.AddItem(
                startingItem,
                startingQuantity))
            {
                Debug.LogWarning(
                    "[DNU Chest] Failed to initialize loot."
                );
            }
        }
    }

    public string GetInteractionPrompt()
    {
        return $"Open {chestName}";
    }

    public bool CanInteract(Transform player)
    {
        if (!isActiveAndEnabled ||
            player == null ||
            storage == null)
            return false;

        if (PlayerInteraction.OnlineSession &&
            !IsSpawned)
            return false;

        return Vector3.Distance(
            player.position,
            transform.position
        ) <= interactionDistance;
    }

    public void Interact(PlayerInput player)
    {
        if (player == null ||
            !PlayerInteraction.CanControlPlayer(player))
            return;

        if (!CanInteract(player.transform))
            return;

        if (!PlayerInteraction.OnlineSession)
        {
            InitializeLoot();
        }

        ChestUI.Open(player, this);
    }

    public bool TakeItem(
        PlayerInput player,
        ItemData item,
        int quantity)
    {
        return RequestTransfer(
            player,
            item,
            quantity,
            true
        );
    }

    public bool DepositItem(
        PlayerInput player,
        ItemData item,
        int quantity)
    {
        return RequestTransfer(
            player,
            item,
            quantity,
            false
        );
    }

    private bool RequestTransfer(
        PlayerInput player,
        ItemData item,
        int quantity,
        bool taking)
    {
        if (player == null ||
            item == null ||
            quantity <= 0)
            return false;

        if (!PlayerInteraction.CanControlPlayer(player))
            return false;

        if (!CanInteract(player.transform))
            return false;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned ||
                string.IsNullOrWhiteSpace(item.itemID))
                return false;

            if (System.Text.Encoding.UTF8.GetByteCount(
                item.itemID) > 61)
                return false;

            RequestTransferRpc(
                new FixedString64Bytes(item.itemID),
                quantity,
                taking
            );

            // Request submitted.
            // Actual transfer is decided by the server.
            return true;
        }

        InitializeLoot();

        return ExecuteTransfer(
            inventory,
            item,
            quantity,
            taking
        );
    }

    [Rpc(SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestTransferRpc(
        FixedString64Bytes itemID,
        int quantity,
        bool taking,
        RpcParams rpcParams = default)
    {
        if (!IsServer ||
            !IsSpawned ||
            quantity <= 0 ||
            itemID.Length == 0)
            return;

        ulong senderID =
            rpcParams.Receive.SenderClientId;

        if (NetworkManager == null)
            return;

        if (!NetworkManager.ConnectedClients.TryGetValue(
            senderID,
            out var client))
            return;

        NetworkObject playerObject =
            client.PlayerObject;

        if (playerObject == null ||
            !playerObject.IsSpawned ||
            playerObject.OwnerClientId != senderID)
            return;

        if (!CanInteract(playerObject.transform))
            return;

        PlayerInventory inventory =
            playerObject.GetComponent<PlayerInventory>();

        if (inventory == null ||
            !inventory.IsSpawned ||
            storage == null ||
            !storage.IsSpawned)
            return;

        InitializeLoot();

        PlayerInventory source =
            taking ? storage : inventory;

        ItemData item = FindItem(
            source,
            itemID.ToString()
        );

        if (item == null)
            return;

        ExecuteTransfer(
            inventory,
            item,
            quantity,
            taking
        );
    }

    private ItemData FindItem(
        PlayerInventory inventory,
        string itemID)
    {
        if (inventory == null)
            return null;

        foreach (var slot in inventory.Items)
        {
            if (slot.item != null &&
                slot.item.itemID == itemID)
            {
                return slot.item;
            }
        }

        return null;
    }

    private bool ExecuteTransfer(
        PlayerInventory inventory,
        ItemData item,
        int quantity,
        bool taking)
    {
        if (inventory == null ||
            storage == null ||
            item == null ||
            quantity <= 0)
            return false;

        if (PlayerInteraction.OnlineSession &&
            !IsServer)
            return false;

        PlayerInventory source =
            taking ? storage : inventory;

        PlayerInventory destination =
            taking ? inventory : storage;

        if (source == destination)
            return false;

        if (source.GetItemCount(item) < quantity)
            return false;

        if (!destination.CanAddItem(item, quantity))
            return false;

        if (!source.RemoveItem(item, quantity))
            return false;

        if (!destination.AddItem(item, quantity))
        {
            if (!source.AddItem(item, quantity))
            {
                Debug.LogError(
                    "[DNU Chest] Transfer rollback failed."
                );
            }

            return false;
        }

        Debug.Log(
            $"[DNU Chest] " +
            $"{(taking ? "Withdraw" : "Deposit")} " +
            $"{quantity}x {item.itemName}"
        );

        return true;
    }
}
