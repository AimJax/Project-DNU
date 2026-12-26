
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;
using Unity.Netcode.Components;

public class SessionManager : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private NetworkManager networkManager;
    [SerializeField] private GameObject playerPrefab;

    private const int MaxOnlinePlayers = 2;

    private bool sessionStarted;

    private void Awake()
    {
        networkManager.ConnectionApprovalCallback +=
            ApproveConnection;
    }

    private void OnDestroy()
    {
        if (networkManager != null)
        {
            networkManager.ConnectionApprovalCallback -=
                ApproveConnection;
        }
    }

    private void ApproveConnection(
        NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        bool isHost =
            request.ClientNetworkId == NetworkManager.ServerClientId;

        bool hasSpace =
            networkManager.ConnectedClientsIds.Count
            < MaxOnlinePlayers;

        response.Approved = isHost || hasSpace;
        response.CreatePlayerObject = response.Approved;
        response.Pending = false;

        response.Position = isHost
            ? new Vector3(0f, 1f, 0f)
            : new Vector3(3f, 1f, 0f);

        response.Rotation = Quaternion.identity;

        if (!response.Approved)
        {
            response.Reason = "Session is full.";
        }
    }

    public void StartSingleplayer()
    {
        if (sessionStarted || networkManager.IsListening)
            return;

        GameObject player = Instantiate(
            playerPrefab,
            new Vector3(0f, 1f, 0f),
            Quaternion.identity);

        player.GetComponent<NetworkTransform>().enabled = false;

        player.GetComponent<PlayerOwnership>()
            .InitializeOfflinePlayer();

        sessionStarted = true;

        Debug.Log("Singleplayer session started.");
    }

    public void StartOnlineHost()
    {
        if (sessionStarted || networkManager.IsListening)
            return;

        sessionStarted = networkManager.StartHost();

        if (sessionStarted)
            Debug.Log("Online host started.");
    }

    public void StartOnlineClient()
    {
        if (sessionStarted || networkManager.IsListening)
            return;

        sessionStarted = networkManager.StartClient();

        if (sessionStarted)
            Debug.Log("Client connection initiated.");
    }

    private void OnGUI()
    {
        if (sessionStarted)
            return;

        GUILayout.BeginArea(
            new Rect(20, 20, 280, 260),
            GUI.skin.box);

        GUILayout.Label("DNU - Session Testing");

        GUILayout.Space(10);

        if (GUILayout.Button(
            "Singleplayer", GUILayout.Height(40)))
        {
            StartSingleplayer();
        }

        if (GUILayout.Button(
            "Host Online Co-op", GUILayout.Height(40)))
        {
            StartOnlineHost();
        }

        if (GUILayout.Button(
            "Join Online Co-op", GUILayout.Height(40)))
        {
            StartOnlineClient();
        }

        GUI.enabled = false;

        GUILayout.Button(
            "Couch Co-op (Pending)",
            GUILayout.Height(40));

        GUI.enabled = true;

        GUILayout.EndArea();
    }
}
