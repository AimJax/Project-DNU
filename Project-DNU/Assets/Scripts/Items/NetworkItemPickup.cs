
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

    public Transform InteractionPoint => transform;

    private bool Available =>
        isActiveAndEnabled &&
        !collected &&
        item != null &&
        quantity > 0 &&
        (PlayerInteraction.OnlineSession
            ? IsSpawned
            : !IsSpawned);

    public override void OnNetworkSpawn()
    {
        collected = false;
    }

    public override void OnNetworkDespawn()
    {
        collected = true;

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

    public string GetInteractionPrompt()
    {
        if (!Available)
            return "";

        return $"Pick Up {item.itemName} x{quantity}";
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
        if (collected || player == null)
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
            (!IsSpawned || !IsServer ||
             !inventory.IsSpawned))
            return false;

        if (!inventory.AddItem(item, quantity))
        {
            Debug.LogWarning(
                $"[DNU Pickup] Pickup rejected: " +
                $"{item.itemName} x{quantity}. " +
                "Check inventory capacity or item configuration.",
                this
            );

            return false;
        }

        collected = true;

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

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone
    )]
    private void PickupRpc(
        RpcParams rpcParams = default)
    {
        if (!IsServer || !IsSpawned || collected)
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
