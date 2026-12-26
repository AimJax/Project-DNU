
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
    private string sessionMessage = "";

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

    private GameObject CreateOfflinePlayer(Vector3 position)
    {
        GameObject player = Instantiate(
            playerPrefab,
            position,
            Quaternion.identity);

        player.GetComponent<NetworkTransform>().enabled = false;

        return player;
    }

    public void StartSingleplayer()
    {
        if (sessionStarted || networkManager.IsListening)
            return;

        GameObject player = CreateOfflinePlayer(
            new Vector3(0f, 1f, 0f));

        player.GetComponent<PlayerOwnership>()
            .InitializeOfflinePlayer();

        sessionStarted = true;

        Debug.Log("Singleplayer session started.");
    }

    public void StartCouchCoop()
    {
        if (sessionStarted || networkManager.IsListening)
            return;

        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        Gamepad gamepad = Gamepad.current;

        // Validate required devices before spawning.
        if (keyboard == null || mouse == null)
        {
            sessionMessage =
                "Keyboard and mouse are required.";
            return;
        }

        if (gamepad == null)
        {
            sessionMessage =
                "Connect a controller to start couch co-op.";
            return;
        }

        // Player 1: keyboard and mouse.
        GameObject playerOne = CreateOfflinePlayer(
            new Vector3(0f, 1f, 0f));

        playerOne.name = "Local Player 1";

        playerOne.GetComponent<PlayerOwnership>()
            .InitializeCouchPlayer(
                "KeyboardMouse",
                new Rect(0f, 0f, 0.5f, 1f),
                true,
                keyboard,
                mouse);

        // Player 2: gamepad.
        GameObject playerTwo = CreateOfflinePlayer(
            new Vector3(3f, 1f, 0f));

        playerTwo.name = "Local Player 2";

        playerTwo.GetComponent<PlayerOwnership>()
            .InitializeCouchPlayer(
                "Gamepad",
                new Rect(0.5f, 0f, 0.5f, 1f),
                false,
                gamepad);

        sessionStarted = true;
        sessionMessage = "";

        Debug.Log("Couch co-op session started.");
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
            new Rect(20, 20, 280, 300),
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

        if (GUILayout.Button(
            "Couch Co-op", GUILayout.Height(40)))
        {
            StartCouchCoop();
        }

        if (!string.IsNullOrEmpty(sessionMessage))
        {
            GUILayout.Space(10);
            GUILayout.Label(sessionMessage);
        }

        GUILayout.EndArea();
    }
}
