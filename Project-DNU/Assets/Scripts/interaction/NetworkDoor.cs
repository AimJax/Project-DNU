
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;
using Unity.Scripting.LifecycleManagement;

[NoAutoStaticsCleanup]
[RequireComponent(typeof(NetworkObject))]
public class NetworkDoor : NetworkBehaviour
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

    private static readonly List<NetworkDoor> doors = new();

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRegistry()
    {
        doors.Clear();
    }

    private bool OnlineSession
    {
        get
        {
            var manager = Unity.Netcode.NetworkManager.Singleton;

            return manager != null &&
                (manager.IsListening ||
                 manager.ShutdownInProgress);
        }
    }

    private bool CurrentOpen =>
        IsSpawned ? isOpen.Value : offlineOpen;

    private bool Available =>
        isActiveAndEnabled &&
        (OnlineSession ? IsSpawned : !IsSpawned);

    private void Awake()
    {
        closedRotation = transform.localRotation;
    }

    private void OnEnable()
    {
        if (!doors.Contains(this))
            doors.Add(this);
    }

    private void OnDisable()
    {
        doors.Remove(this);
    }

    public override void OnNetworkSpawn()
    {
        transform.localRotation = GetTargetRotation();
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
        if (Available)
        {
            transform.localRotation =
                Quaternion.RotateTowards(
                    transform.localRotation,
                    GetTargetRotation(),
                    openSpeed * Time.deltaTime
                );
        }

        if (doors.Count == 0 || doors[0] != this)
            return;

        foreach (PlayerInput player in PlayerInput.all)
        {
            if (!CanControlPlayer(player))
                continue;

            if (!InteractionPressed(player))
                continue;

            NetworkDoor target = FindNearestDoor(player);

            if (target != null)
                target.RequestInteraction(player);
        }
    }

    private bool CanControlPlayer(PlayerInput player)
    {
        if (player == null ||
            !player.isActiveAndEnabled ||
            !player.inputIsActive)
            return false;

        if (player.GetComponent<PlayerOwnership>() == null)
            return false;

        if (player.currentActionMap == null ||
            player.currentActionMap.name != "Gameplay")
            return false;

        NetworkObject playerObject =
            player.GetComponent<NetworkObject>();

        if (playerObject == null)
            return false;

        if (OnlineSession)
        {
            return playerObject.IsSpawned &&
                   playerObject.IsOwner;
        }

        return !playerObject.IsSpawned;
    }

    private bool InteractionPressed(PlayerInput player)
    {
        bool usingGamepad =
            player.currentControlScheme == "Gamepad";

        foreach (InputDevice device in player.devices)
        {
            if (!usingGamepad &&
                device is Keyboard keyboard &&
                keyboard.eKey.wasPressedThisFrame)
                return true;

            if (usingGamepad &&
                device is Gamepad gamepad &&
                gamepad.buttonWest.wasPressedThisFrame)
                return true;
        }

        return false;
    }

    private static NetworkDoor FindNearestDoor(PlayerInput player)
    {
        NetworkDoor nearest = null;
        float nearestDistance = float.PositiveInfinity;

        foreach (NetworkDoor door in doors)
        {
            if (door == null || !door.Available)
                continue;

            float distance = Vector3.Distance(
                player.transform.position,
                door.transform.position
            );

            if (distance > door.interactionDistance)
                continue;

            if (distance < nearestDistance)
            {
                nearest = door;
                nearestDistance = distance;
            }
        }

        return nearest;
    }

    private void RequestInteraction(PlayerInput player)
    {
        if (!Available)
            return;

        if (OnlineSession)
        {
            if (IsSpawned && IsClient)
                ToggleDoorRpc();
        }
        else
        {
            if (!CanControlPlayer(player))
                return;

            if (!CanInteract(player.transform.position))
                return;

            offlineOpen = !offlineOpen;

            nextInteractionTime =
                Time.time + interactionCooldown;
        }
    }

    private bool CanInteract(Vector3 playerPosition)
    {
        if (Time.time < nextInteractionTime)
            return false;

        return Vector3.Distance(
            playerPosition,
            transform.position
        ) <= interactionDistance;
    }

    [Rpc(SendTo.Server,
        InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleDoorRpc(RpcParams rpcParams = default)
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

        if (!CanInteract(client.PlayerObject.transform.position))
            return;

        isOpen.Value = !isOpen.Value;

        nextInteractionTime =
            Time.time + interactionCooldown;
    }

    private void OnGUI()
    {
        if (doors.Count == 0 || doors[0] != this)
            return;

        foreach (PlayerInput player in PlayerInput.all)
        {
            if (!CanControlPlayer(player))
                continue;

            NetworkDoor nearest = FindNearestDoor(player);

            if (nearest == null)
                continue;

            Camera cam = player.camera;

            if (cam == null || !cam.enabled)
                continue;

            bool usingGamepad =
                player.currentControlScheme == "Gamepad";

            string button = usingGamepad
                ? "[X / Square]"
                : "[E]";

            string action = nearest.CurrentOpen
                ? "Close Door"
                : "Open Door";

            Rect viewport = cam.pixelRect;

            float width = Mathf.Min(
                250f, viewport.width - 12f);

            float x = viewport.x +
                (viewport.width - width) / 2f;

            float y = Screen.height -
                viewport.yMax +
                viewport.height * 0.75f;

            GUIStyle style = new GUIStyle(GUI.skin.box);
            style.fontSize = 18;
            style.alignment = TextAnchor.MiddleCenter;
            style.normal.textColor = Color.white;

            GUI.Box(
                new Rect(x, y, width, 45f),
                button + " " + action,
                style
            );
        }
    }
}
