
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

public class NetworkDoor : NetworkBehaviour
{
    [Header("Door Settings")]
    public float openAngle = 90f;
    public float openSpeed = 180f;
    public float interactionDistance = 2.5f;

    private NetworkVariable<bool> isOpen = new(false);

    private Quaternion closedRotation;
    private float nextInteractionTime;

    private void Awake()
    {
        closedRotation = transform.localRotation;
    }

    public override void OnNetworkSpawn()
    {
        transform.localRotation = GetTargetRotation();
    }

    private Quaternion GetTargetRotation()
    {
        return closedRotation *
            Quaternion.Euler(
                0,
                isOpen.Value ? openAngle : 0,
                0
            );
    }

    private void Update()
    {
        if (!IsSpawned) return;

        transform.localRotation = Quaternion.RotateTowards(
            transform.localRotation,
            GetTargetRotation(),
            openSpeed * Time.deltaTime
        );

        if (!IsClient) return;
        if (!IsNearestDoor()) return;
        if (Keyboard.current == null) return;

        if (Keyboard.current.eKey.wasPressedThisFrame)
        {
            ToggleDoorRpc();
        }
    }

    private bool IsNearestDoor()
    {
        if (!IsSpawned || !IsClient) return false;

        var player = NetworkManager.LocalClient.PlayerObject;

        if (player == null) return false;

        Vector3 position = player.transform.position;

        float distance = Vector3.Distance(
            position,
            transform.position
        );

        if (distance > interactionDistance) return false;

        foreach (var door in FindObjectsByType<NetworkDoor>(
            FindObjectsSortMode.None))
        {
            if (door == this || !door.IsSpawned) continue;

            float otherDistance = Vector3.Distance(
                position,
                door.transform.position
            );

            if (otherDistance > door.interactionDistance)
                continue;

            if (otherDistance < distance)
                return false;

            if (otherDistance == distance &&
                door.NetworkObjectId < NetworkObjectId)
                return false;
        }

        return true;
    }

    private void OnGUI()
    {
        if (!IsNearestDoor()) return;

        string message = isOpen.Value
            ? "[E] Close Door"
            : "[E] Open Door";

        GUIStyle style = new GUIStyle(GUI.skin.box);
        style.fontSize = 20;
        style.alignment = TextAnchor.MiddleCenter;
        style.normal.textColor = Color.white;

        GUI.Box(
            new Rect(
                Screen.width / 2f - 110f,
                Screen.height * 0.75f,
                220f,
                45f
            ),
            message,
            style
        );
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ToggleDoorRpc(RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;

        if (!NetworkManager.ConnectedClients.TryGetValue(
            clientId, out var client)) return;

        if (client.PlayerObject == null) return;

        float distance = Vector3.Distance(
            client.PlayerObject.transform.position,
            transform.position
        );

        if (distance > interactionDistance) return;

        if (Time.time < nextInteractionTime) return;

        nextInteractionTime = Time.time + 0.5f;

        isOpen.Value = !isOpen.Value;
    }
}
