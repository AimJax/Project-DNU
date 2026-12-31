using System;
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(PlayerInventory))]
public class PlayerItemDrop : NetworkBehaviour
{
    [Header("Drop Settings")]
    [SerializeField]
    private float dropDistance = 1.2f;

    [SerializeField]
    private LayerMask groundMask = ~0;

    private PlayerInventory inventory;
    private PlayerInput playerInput;
    private CombatHealth health;

    private void Awake()
    {
        inventory = GetComponent<PlayerInventory>();
        playerInput = GetComponent<PlayerInput>();
        health = GetComponent<CombatHealth>();
    }

    public bool RequestDrop(
        ulong stackID,
        int amount = 1)
    {
        if (!isActiveAndEnabled ||
            stackID == 0 ||
            amount <= 0 ||
            inventory == null ||
            playerInput == null)
            return false;

        if (!PlayerInteraction.CanControlPlayer(playerInput))
            return false;

        if (!InventoryMenuFocus.IsOpen(
            playerInput,
            InventoryMenuFocus.Menu.Inventory))
            return false;

        if (!inventory.TryGetStack(stackID, out var slot))
            return false;

        if (slot.item == null ||
            slot.quantity < amount ||
            slot.item.worldPrefab == null)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned || !IsOwner)
                return false;

            RequestDropRpc(stackID, amount);

            return true;
        }

        if (IsSpawned)
            return false;

        return ExecuteDrop(stackID, amount);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Owner
    )]
    private void RequestDropRpc(
        ulong stackID,
        int amount,
        RpcParams rpcParams = default)
    {
        if (!IsServer ||
            !IsSpawned ||
            stackID == 0 ||
            amount <= 0)
            return;

        ulong senderID =
            rpcParams.Receive.SenderClientId;

        if (!InteractionSecurity.TryValidateSender(
            NetworkManager,
            senderID,
            out NetworkObject senderPlayer))
            return;

        if (senderPlayer != NetworkObject ||
            OwnerClientId != senderID)
            return;

        ExecuteDrop(stackID, amount);
    }

    private bool ExecuteDrop(
        ulong stackID,
        int amount)
    {
        if (!isActiveAndEnabled ||
            inventory == null ||
            stackID == 0 ||
            amount <= 0)
            return false;

        if (health != null && health.IsDead)
            return false;

        bool online = PlayerInteraction.OnlineSession;

        if (online)
        {
            if (!IsServer ||
                !IsSpawned ||
                !inventory.IsSpawned)
                return false;
        }
        else if (IsSpawned || inventory.IsSpawned)
        {
            return false;
        }

        // Validate the actual stack on the authority.

        if (!inventory.TryGetStack(
            stackID,
            out var slot))
            return false;

        ItemData item = slot.item;

        if (item == null ||
            slot.quantity < amount ||
            item.worldPrefab == null)
            return false;

        GameObject prefab = item.worldPrefab;

        NetworkObject prefabNetworkObject =
            prefab.GetComponent<NetworkObject>();

        NetworkItemPickup prefabPickup =
            prefab.GetComponent<NetworkItemPickup>();

        if (prefabNetworkObject == null ||
            prefabPickup == null ||
            !prefab.activeSelf ||
            !prefabPickup.enabled)
        {
            Debug.LogWarning(
                "[DNU Drop] Invalid pickup prefab."
            );

            return false;
        }

        if (prefabPickup.item != item)
        {
            Debug.LogWarning(
                "[DNU Drop] Pickup item configuration mismatch."
            );

            return false;
        }

        if (online)
        {
            if (NetworkManager == null ||
                !NetworkManager.NetworkConfig.Prefabs.Contains(
                    prefab))
            {
                Debug.LogWarning(
                    "[DNU Drop] Prefab is not registered."
                );

                return false;
            }
        }

        if (!TryFindDropPosition(out Vector3 position))
        {
            Debug.Log(
                "[DNU Drop] No suitable ground found."
            );

            return false;
        }

        GameObject dropped = null;
        NetworkObject droppedNetwork = null;

        bool removed = false;

        try
        {
            dropped = Instantiate(
                prefab,
                position,
                Quaternion.Euler(
                    0f,
                    transform.eulerAngles.y,
                    0f
                )
            );

            droppedNetwork =
                dropped.GetComponent<NetworkObject>();

            NetworkItemPickup droppedPickup =
                dropped.GetComponent<NetworkItemPickup>();

            // Configure quantity before network spawning.

            if (droppedNetwork == null ||
                droppedPickup == null ||
                !droppedPickup.ConfigureQuantity(amount))
            {
                dropped.SetActive(false);
                Destroy(dropped);

                return false;
            }

            // Remove the requested amount from the stack.

            if (!inventory.RemoveItemFromStack(
                stackID,
                item,
                amount))
            {
                dropped.SetActive(false);
                Destroy(dropped);

                return false;
            }

            removed = true;

            if (online)
            {
                droppedNetwork.Spawn(true);

                if (!droppedNetwork.IsSpawned)
                {
                    throw new InvalidOperationException(
                        "Network pickup failed to spawn."
                    );
                }
            }

            Debug.Log(
                $"[DNU Drop] Dropped {amount}x {item.itemName}"
            );

            return true;
        }
        catch (Exception exception)
        {
            bool cleanupSucceeded = true;

            try
            {
                if (droppedNetwork != null &&
                    droppedNetwork.IsSpawned)
                {
                    droppedNetwork.Despawn(true);
                }
                else if (dropped != null)
                {
                    dropped.SetActive(false);
                    Destroy(dropped);
                }
            }
            catch (Exception cleanupError)
            {
                cleanupSucceeded = false;

                Debug.LogError(
                    "[DNU Drop] Cleanup failed: " +
                    cleanupError.Message
                );
            }

            // Refund the original amount only after
            // the failed pickup has been removed.

            if (removed && cleanupSucceeded)
            {
                if (!inventory.AddItem(item, amount))
                {
                    Debug.LogError(
                        "[DNU Drop] Item refund failed."
                    );
                }
            }

            Debug.LogError(
                "[DNU Drop] " + exception.Message
            );

            return false;
        }
    }

    private bool TryFindDropPosition(
        out Vector3 position)
    {
        position = Vector3.zero;

        Vector3 forward = transform.forward;

        forward.y = 0f;

        if (forward.sqrMagnitude < 0.001f)
            return false;

        forward.Normalize();

        float distance = Mathf.Clamp(
            dropDistance, 0.8f, 2f
        );

        Vector3 origin =
            transform.position +
            Vector3.up * 0.8f;

        RaycastHit[] obstacles = Physics.RaycastAll(
            origin,
            forward,
            distance,
            Physics.AllLayers,
            QueryTriggerInteraction.Ignore
        );

        foreach (RaycastHit obstacle in obstacles)
        {
            if (obstacle.collider == null)
                continue;

            if (obstacle.collider.transform.IsChildOf(
                transform))
                continue;

            return false;
        }

        Vector3 rayOrigin =
            origin + forward * distance;

        RaycastHit[] hits = Physics.RaycastAll(
            rayOrigin,
            Vector3.down,
            4f,
            groundMask,
            QueryTriggerInteraction.Ignore
        );

        float nearest = float.PositiveInfinity;
        RaycastHit ground = default;

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null)
                continue;

            if (hit.collider.GetComponentInParent<PlayerInput>()
                != null)
                continue;

            if (hit.collider.GetComponentInParent<NetworkItemPickup>()
                != null)
                continue;

            if (hit.distance < nearest)
            {
                nearest = hit.distance;
                ground = hit;
            }
        }

        if (ground.collider == null ||
            ground.normal.y < 0.65f)
            return false;

        Vector3 candidate =
            ground.point + Vector3.up * 0.025f;

        if (Physics.CheckSphere(
            candidate + Vector3.up * 0.1f,
            0.07f,
            Physics.AllLayers,
            QueryTriggerInteraction.Ignore))
            return false;

        position = candidate;

        return true;
    }
}