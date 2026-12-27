
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

[RequireComponent(typeof(NetworkObject))]
public class NetworkDoor :
    NetworkBehaviour, IInteractable
{
    [Header("Door Settings")]
    public float openAngle = 90f;
    public float openSpeed = 180f;
    public float interactionDistance = 2.5f;
    public float interactionCooldown = 0.5f;

    private NetworkVariable<bool> isOpen = new(false);

    private bool offlineOpen;
    private Quaternion closedRotation;
    private float nextInteractionTime;

    public Transform InteractionPoint => transform;

    private bool CurrentOpen =>
        IsSpawned ? isOpen.Value : offlineOpen;

    private bool Available =>
        isActiveAndEnabled &&
        (PlayerInteraction.OnlineSession
            ? IsSpawned
            : !IsSpawned);

    private void Awake()
    {
        closedRotation = transform.localRotation;
    }

    public override void OnNetworkSpawn()
    {
        transform.localRotation =
            GetTargetRotation();

        nextInteractionTime = 0f;
    }

    public override void OnNetworkDespawn()
    {
        offlineOpen = false;
        nextInteractionTime = 0f;
    }

    private Quaternion GetTargetRotation()
    {
        return closedRotation * Quaternion.Euler(
            0f,
            CurrentOpen ? openAngle : 0f,
            0f
        );
    }

    private void Update()
    {
        if (!Available)
            return;

        transform.localRotation =
            Quaternion.RotateTowards(
                transform.localRotation,
                GetTargetRotation(),
                openSpeed * Time.deltaTime
            );
    }

    public string GetInteractionPrompt()
    {
        return CurrentOpen
            ? "Close Door"
            : "Open Door";
    }

    public bool CanInteract(Transform player)
    {
        if (!Available || player == null)
            return false;

        float distance = Vector3.Distance(
            player.position,
            InteractionPoint.position
        );

        return distance <= interactionDistance;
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
                ToggleDoorRpc();
        }
        else
        {
            if (Time.time < nextInteractionTime)
                return;

            offlineOpen = !offlineOpen;

            nextInteractionTime =
                Time.time + interactionCooldown;
        }
    }

    [Rpc(
        SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone
    )]
    private void ToggleDoorRpc(
        RpcParams rpcParams = default)
    {
        if (!IsServer || !IsSpawned)
            return;

        ulong clientId =
            rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.TryGetValue(
            clientId, out var client))
            return;

        if (client.PlayerObject == null)
            return;

        if (!CanInteract(client.PlayerObject.transform))
            return;

        if (Time.time < nextInteractionTime)
            return;

        isOpen.Value = !isOpen.Value;

        nextInteractionTime =
            Time.time + interactionCooldown;
    }
}
