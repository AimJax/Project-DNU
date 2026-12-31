using System.Collections.Generic;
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

    [Header("Lid Animation")]
    public Transform lidPivot;

    public float openAngle = -100f;

    [Min(0.01f)]
    public float openDuration = 0.4f;

    [Min(0.01f)]
    public float closeDuration = 0.35f;

    private PlayerInventory storage;
    private bool initialized;

    private Quaternion closedRotation;
    private float lidProgress;

    private readonly HashSet<PlayerInput>
        localViewers = new();

    private sealed class RemoteViewer
    {
        public NetworkObject playerObject;
        public double expiresAt;
    }

    private readonly Dictionary<ulong, RemoteViewer>
        networkViewers = new();

    private readonly List<ulong>
        expiredViewers = new();

    private NetworkVariable<bool> isLidOpen =
        new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

    private const double ViewerRefreshInterval = 1.0;
    private const double ViewerTimeout = 5.0;

    private bool viewerRequestSent;
    private double nextViewerRefresh;

    public Transform InteractionPoint => transform;

    public PlayerInventory Storage => storage;

    private void Awake()
    {
        storage = GetComponent<PlayerInventory>();
        storage.maxSlots = maxSlots;

        if (lidPivot != null)
        {
            closedRotation = lidPivot.localRotation;
        }
    }

    public override void OnNetworkSpawn()
    {
        localViewers.Clear();
        networkViewers.Clear();
        expiredViewers.Clear();

        viewerRequestSent = false;
        nextViewerRefresh = 0.0;

        if (IsServer)
        {
            isLidOpen.Value = false;
        }

        lidProgress = isLidOpen.Value ? 1f : 0f;

        ApplyLidRotation();
    }

    protected override void OnNetworkPostSpawn()
    {
        if (IsServer)
        {
            InitializeLoot();
        }
    }

    public override void OnNetworkDespawn()
    {
        localViewers.Clear();
        networkViewers.Clear();
        expiredViewers.Clear();

        viewerRequestSent = false;
        nextViewerRefresh = 0.0;

        lidProgress = 0f;

        ApplyLidRotation();
    }

    private void Update()
    {
        RefreshLocalViewers();

        bool online = PlayerInteraction.OnlineSession;

        if (online)
        {
            if (!IsSpawned)
            {
                AnimateLid(false);
                return;
            }

            if (IsClient)
            {
                RefreshViewerRequest();
            }

            if (IsServer)
            {
                RefreshNetworkViewers();
            }

            AnimateLid(isLidOpen.Value);
        }
        else
        {
            AnimateLid(localViewers.Count > 0);
        }
    }

    private void RefreshLocalViewers()
    {
        localViewers.RemoveWhere(
            player =>
                player == null ||
                !PlayerInteraction.CanControlPlayer(player) ||
                !InventoryMenuFocus.IsOpen(
                    player,
                    InventoryMenuFocus.Menu.Chest) ||
                !CanInteract(player.transform)
        );
    }

    private void RefreshViewerRequest()
    {
        if (NetworkManager == null ||
            NetworkManager.ShutdownInProgress)
            return;

        bool hasViewers = localViewers.Count > 0;

        double now =
            Time.realtimeSinceStartupAsDouble;

        if (hasViewers)
        {
            if (!viewerRequestSent ||
                now >= nextViewerRefresh)
            {
                SetViewerRpc(true);

                viewerRequestSent = true;

                nextViewerRefresh =
                    now + ViewerRefreshInterval;
            }
        }
        else if (viewerRequestSent)
        {
            SetViewerRpc(false);

            viewerRequestSent = false;
            nextViewerRefresh = 0.0;
        }
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone
    )]
    private void SetViewerRpc(
        bool viewing,
        RpcParams rpcParams = default)
    {
        if (!IsServer || !IsSpawned)
            return;

        if (NetworkManager == null ||
            NetworkManager.ShutdownInProgress)
            return;

        ulong senderID =
            rpcParams.Receive.SenderClientId;

        // A client may only close its own viewing session.
        if (!viewing)
        {
            networkViewers.Remove(senderID);

            UpdateNetworkLidState();

            return;
        }

        if (!InteractionSecurity.TryValidateSender(
            NetworkManager,
            senderID,
            out NetworkObject playerObject))
            return;

        if (!CanInteract(playerObject.transform))
            return;

        networkViewers[senderID] =
            new RemoteViewer
            {
                playerObject = playerObject,

                expiresAt =
                    Time.realtimeSinceStartupAsDouble +
                    ViewerTimeout
            };

        UpdateNetworkLidState();
    }

    private void RefreshNetworkViewers()
    {
        if (NetworkManager == null ||
            NetworkManager.ShutdownInProgress)
            return;

        expiredViewers.Clear();

        double now =
            Time.realtimeSinceStartupAsDouble;

        foreach (var pair in networkViewers)
        {
            ulong clientID = pair.Key;
            RemoteViewer viewer = pair.Value;

            if (viewer.playerObject == null ||
                !viewer.playerObject.IsSpawned ||
                !viewer.playerObject.gameObject.activeInHierarchy ||
                viewer.playerObject.OwnerClientId != clientID ||
                now >= viewer.expiresAt)
            {
                expiredViewers.Add(clientID);
                continue;
            }

            if (!NetworkManager.ConnectedClients.TryGetValue(
                clientID,
                out var client))
            {
                expiredViewers.Add(clientID);
                continue;
            }

            if (client.PlayerObject != viewer.playerObject ||
                !CanInteract(viewer.playerObject.transform))
            {
                expiredViewers.Add(clientID);
            }
        }

        foreach (ulong clientID in expiredViewers)
        {
            networkViewers.Remove(clientID);
        }

        UpdateNetworkLidState();
    }

    private void UpdateNetworkLidState()
    {
        if (!IsServer || !IsSpawned)
            return;

        bool shouldOpen = networkViewers.Count > 0;

        if (isLidOpen.Value != shouldOpen)
        {
            isLidOpen.Value = shouldOpen;
        }
    }

    private void AnimateLid(bool opening)
    {
        if (lidPivot == null)
            return;

        float target = opening ? 1f : 0f;

        float duration = opening
            ? openDuration
            : closeDuration;

        lidProgress = Mathf.MoveTowards(
            lidProgress,
            target,
            Time.deltaTime /
            Mathf.Max(0.01f, duration)
        );

        ApplyLidRotation();
    }

    private void ApplyLidRotation()
    {
        if (lidPivot == null)
            return;

        float smoothProgress = Mathf.SmoothStep(
            0f,
            1f,
            lidProgress
        );

        float angle =
            openAngle * smoothProgress;

        lidPivot.localRotation =
            closedRotation *
            Quaternion.Euler(angle, 0f, 0f);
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

        bool alreadyViewing =
            InventoryMenuFocus.IsOpen(
                player,
                InventoryMenuFocus.Menu.Chest
            );

        if (alreadyViewing)
            return;

        ChestUI.Open(player, this);

        if (InventoryMenuFocus.IsOpen(
            player,
            InventoryMenuFocus.Menu.Chest))
        {
            localViewers.Add(player);
        }
    }

    public bool TakeItem(
        PlayerInput player,
        ulong stackID,
        ItemData item,
        int quantity)
    {
        return RequestTransfer(
            player,
            stackID,
            item,
            quantity,
            true
        );
    }

    public bool DepositItem(
        PlayerInput player,
        ulong stackID,
        ItemData item,
        int quantity)
    {
        return RequestTransfer(
            player,
            stackID,
            item,
            quantity,
            false
        );
    }

    private bool RequestTransfer(
        PlayerInput player,
        ulong stackID,
        ItemData item,
        int quantity,
        bool taking)
    {
        if (player == null ||
            stackID == 0 ||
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

        PlayerInventory source =
            taking ? storage : inventory;

        if (!source.TryGetStack(
            stackID,
            out var selectedStack))
            return false;

        if (selectedStack.item != item ||
            selectedStack.quantity < quantity)
            return false;

        if (PlayerInteraction.OnlineSession)
        {
            if (!IsSpawned ||
                !IsClient ||
                string.IsNullOrWhiteSpace(item.itemID))
                return false;

            if (System.Text.Encoding.UTF8.GetByteCount(
                item.itemID) > 61)
                return false;

            RequestTransferRpc(
                stackID,
                new FixedString64Bytes(item.itemID),
                quantity,
                taking
            );

            return true;
        }

        InitializeLoot();

        return ExecuteTransfer(
            inventory,
            stackID,
            item,
            quantity,
            taking
        );
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone
    )]
    private void RequestTransferRpc(
        ulong stackID,
        FixedString64Bytes itemID,
        int quantity,
        bool taking,
        RpcParams rpcParams = default)
    {
        if (!IsServer || !IsSpawned)
            return;

        ulong senderID =
            rpcParams.Receive.SenderClientId;

        if (!InteractionSecurity.TryValidateSender(
            NetworkManager,
            senderID,
            out NetworkObject playerObject))
            return;

        if (stackID == 0 ||
            quantity <= 0 ||
            itemID.Length == 0)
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

        if (!source.TryGetStack(
            stackID,
            out var selectedStack))
            return;

        if (selectedStack.item == null ||
            selectedStack.item.itemID != itemID.ToString() ||
            selectedStack.quantity < quantity)
            return;

        ExecuteTransfer(
            inventory,
            stackID,
            selectedStack.item,
            quantity,
            taking
        );
    }

    private bool ExecuteTransfer(
        PlayerInventory inventory,
        ulong stackID,
        ItemData item,
        int quantity,
        bool taking)
    {
        if (inventory == null ||
            storage == null ||
            stackID == 0 ||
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

        if (!source.TryGetStack(
            stackID,
            out var selectedStack))
            return false;

        if (selectedStack.item != item ||
            selectedStack.quantity < quantity)
            return false;

        if (destination.IsSpawned &&
            (string.IsNullOrWhiteSpace(item.itemID) ||
            System.Text.Encoding.UTF8.GetByteCount(
                item.itemID) > 61))
            return false;

        if (!destination.CanAddItem(item, quantity))
            return false;

        if (!source.RemoveItemFromStack(
            stackID,
            item,
            quantity))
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
            $"{quantity}x {item.itemName} " +
            $"from stack {stackID}"
        );

        return true;
    }
}