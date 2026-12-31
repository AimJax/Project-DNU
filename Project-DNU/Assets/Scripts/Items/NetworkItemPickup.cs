using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

[RequireComponent(typeof(NetworkObject))]
public class NetworkItemPickup :
    NetworkBehaviour, IInteractable
{
    [Header("Item Settings")]
    public ItemData item;

    [Min(1)]
    public int quantity = 1;

    [Header("Interaction Settings")]
    public float interactionDistance = 2.5f;

    private bool collected;
    private bool collecting;

    private NetworkVariable<int> networkQuantity =
        new NetworkVariable<int>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    public int CurrentQuantity =>
        IsSpawned
            ? networkQuantity.Value
            : quantity;

    public Transform InteractionPoint => transform;

    private bool Available =>
        isActiveAndEnabled &&
        !collected &&
        !collecting &&
        item != null &&
        CurrentQuantity > 0 &&
        (PlayerInteraction.OnlineSession
            ? IsSpawned
            : !IsSpawned);

    public bool ConfigureQuantity(int amount)
    {
        if (IsSpawned ||
            collected ||
            item == null ||
            amount <= 0)
            return false;

        quantity = amount;

        return true;
    }

    public override void OnNetworkSpawn()
    {
        collected = false;
        collecting = false;

        if (IsServer)
        {
            networkQuantity.Value =
                Mathf.Max(0, quantity);
        }
    }

    public override void OnNetworkDespawn()
    {
        collected = true;
        collecting = false;

        HidePickup();
    }

    public string GetInteractionPrompt()
    {
        if (!Available)
            return "";

        return $"Pick Up {item.itemName} x{CurrentQuantity}";
    }

    public bool CanInteract(Transform player)
    {
        if (!Available || player == null)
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

        if (PlayerInteraction.OnlineSession)
        {
            if (IsSpawned && IsClient)
                PickupRpc();
        }
        else
        {
            TryCollect(player.gameObject);
        }
    }

    private bool TryCollect(GameObject player)
    {
        if (collected ||
            collecting ||
            player == null)
            return false;

        if (IsSpawned && !IsServer)
            return false;

        if (!CanInteract(player.transform))
            return false;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
        {
            Debug.LogError(
                "[DNU Pickup] PlayerInventory is missing."
            );

            return false;
        }

        if (PlayerInteraction.OnlineSession &&
            (!IsSpawned ||
             !IsServer ||
             !inventory.IsSpawned))
            return false;

        int remaining = CurrentQuantity;

        if (remaining <= 0)
            return false;

        collecting = true;

        try
        {
            // Pick up exactly one item per interaction.

            if (!inventory.AddItem(item, 1))
            {
                Debug.LogWarning(
                    $"[DNU Pickup] Pickup rejected: " +
                    $"{item.itemName}. Inventory may be full.",
                    this
                );

                return false;
            }

            // Reduce the quantity only after a successful pickup.

            remaining--;

            if (IsSpawned)
            {
                networkQuantity.Value = remaining;
            }

            quantity = remaining;

            Debug.Log(
                $"[DNU Pickup] Collected 1x {item.itemName}. " +
                $"Remaining on ground: {remaining}"
            );

            // Keep the pickup alive while items remain.

            if (remaining > 0)
                return true;

            // Remove the pickup only when the last item is collected.

            collected = true;

            HidePickup();

            if (IsSpawned && IsServer)
            {
                if (NetworkObject.InScenePlaced == true)
                {
                    NetworkObject.Despawn(false);
                }
                else
                {
                    NetworkObject.Despawn(true);
                }
            }
            else
            {
                Destroy(gameObject);
            }

            return true;
        }
        finally
        {
            collecting = false;
        }
    }

    private void HidePickup()
    {
        foreach (Renderer renderer in
            GetComponentsInChildren<Renderer>(true))
        {
            renderer.enabled = false;
        }

        foreach (Collider collider in
            GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
        }
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone
    )]
    private void PickupRpc(
        RpcParams rpcParams = default)
    {
        if (!IsServer ||
            !IsSpawned ||
            collected ||
            collecting)
            return;

        ulong clientId =
            rpcParams.Receive.SenderClientId;

        if (!InteractionSecurity.TryValidateSender(
            NetworkManager,
            clientId,
            out NetworkObject playerObject))
            return;

        TryCollect(playerObject.gameObject);
    }
}