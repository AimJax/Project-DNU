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

    public bool RequestDrop(ulong stackID)
    {
        if (!isActiveAndEnabled ||
            stackID == 0 ||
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
            slot.quantity <= 0 ||
            slot.item.worldPrefab == null)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned || !IsOwner)
                return false;

            RequestDropRpc(stackID);

            return true;
        }

        if (IsSpawned)
            return false;

        return ExecuteDrop(stackID);
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Owner
    )]
    private void RequestDropRpc(
        ulong stackID,
        RpcParams rpcParams = default)
    {
        if (!IsServer ||
            !IsSpawned ||
            stackID == 0)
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

        ExecuteDrop(stackID);
    }

    private bool ExecuteDrop(ulong stackID)
    {
        if (!isActiveAndEnabled ||
            inventory == null ||
            stackID == 0)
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

        if (!inventory.TryGetStack(stackID, out var slot))
            return false;

        ItemData item = slot.item;

        if (item == null ||
            slot.quantity <= 0 ||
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

        // V1 drops exactly one item.
        // Both peers must have the same prefab configuration.

        if (prefabPickup.item != item ||
            prefabPickup.quantity != 1)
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

            // Remove exactly one item from the selected stack.

            if (!inventory.RemoveItemFromStack(
                stackID,
                item,
                1))
            {
                Destroy(dropped);

                return false;
            }

            removed = true;

            // Online: server spawns the item for every client.
            // Offline: the local pickup already exists.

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
                $"[DNU Drop] Dropped 1x {item.itemName}"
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

            // Refund only if the failed pickup was removed.

            if (removed && cleanupSucceeded)
            {
                if (!inventory.AddItem(item, 1))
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

        // Reject a drop through solid obstacles.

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

        // Prevent dropping inside another solid object.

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