
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;
using Unity.Netcode.Components;
using Netcode.Transports;

public class SessionManager : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private NetworkManager networkManager;
    [SerializeField] private GameObject playerPrefab;
    [SerializeField] private SteamLobbyManager steamLobbyManager;

    private const int MaxOnlinePlayers = 2;

    private bool sessionStarted;
    private bool sessionStarting;
    private string sessionMessage = "";

    private void Awake()
    {
        networkManager.ConnectionApprovalCallback +=
            ApproveConnection;

        if (steamLobbyManager != null)
        {
            steamLobbyManager.LobbyCreationCompleted +=
                OnLobbyCreationCompleted;
        }
    }

    private void OnDestroy()
    {
        if (networkManager != null)
        {
            networkManager.ConnectionApprovalCallback -=
                ApproveConnection;
        }

        if (steamLobbyManager != null)
        {
            steamLobbyManager.LobbyCreationCompleted -=
                OnLobbyCreationCompleted;
        }
    }

    private bool CanStartSession()
    {
        return !sessionStarted &&
               !sessionStarting &&
               !networkManager.IsListening;
    }

    private void ApproveConnection(
        NetworkManager.ConnectionApprovalRequest request,
        NetworkManager.ConnectionApprovalResponse response)
    {
        bool isHost =
            request.ClientNetworkId ==
            NetworkManager.ServerClientId;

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

        player.GetComponent<NetworkTransform>()
            .enabled = false;

        return player;
    }

    public void StartSingleplayer()
    {
        if (!CanStartSession())
            return;

        GameObject player = CreateOfflinePlayer(
            new Vector3(0f, 1f, 0f));

        player.GetComponent<PlayerOwnership>()
            .InitializeOfflinePlayer();

        sessionStarted = true;
        sessionMessage = "";

        Debug.Log("Singleplayer session started.");
    }

    public void StartCouchCoop()
    {
        if (!CanStartSession())
            return;

        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        Gamepad gamepad = Gamepad.current;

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
        if (!CanStartSession())
            return;

        if (!SteamBootstrap.Initialized)
        {
            sessionMessage =
                "Steam is unavailable. Start Steam first.";
            return;
        }

        if (steamLobbyManager == null)
        {
            sessionMessage =
                "Steam Lobby Manager reference is missing.";

            Debug.LogError("[DNU Session] " + sessionMessage);
            return;
        }

        SteamNetworkingSocketsTransport steamTransport =
            networkManager.GetComponent<
                SteamNetworkingSocketsTransport>();

        if (steamTransport == null)
        {
            sessionMessage =
                "Steam transport is missing.";

            Debug.LogError("[DNU Session] " + sessionMessage);
            return;
        }

        networkManager.NetworkConfig.NetworkTransport =
            steamTransport;

        sessionStarting = true;
        sessionMessage = "Creating Steam lobby...";

        if (!steamLobbyManager.CreateLobby())
        {
            sessionStarting = false;
            sessionMessage = "Unable to create Steam lobby.";
        }
    }

    private void OnLobbyCreationCompleted(bool success)
    {
        if (!sessionStarting)
            return;

        if (!success)
        {
            sessionStarting = false;
            sessionMessage = "Steam lobby creation failed.";
            return;
        }

        sessionMessage = "Starting Steam network host...";

        bool hostStarted = networkManager.StartHost();

        if (!hostStarted)
        {
            steamLobbyManager.LeaveLobby();

            sessionStarting = false;
            sessionMessage = "Unable to start network host.";

            Debug.LogWarning(
                "[DNU Session] Host startup failed.");

            return;
        }

        if (!steamLobbyManager.OpenLobby())
        {
            networkManager.Shutdown();
            steamLobbyManager.LeaveLobby();

            sessionStarting = false;
            sessionMessage = "Unable to open Steam lobby.";

            return;
        }

        sessionStarted = true;
        sessionStarting = false;
        sessionMessage = "";

        Debug.Log(
            "[DNU Session] Steam online host started.");

        Debug.Log(
            "[DNU Session] Active transport: " +
            networkManager.NetworkConfig.NetworkTransport
                .GetType().Name);
    }

    public void StartOnlineClient()
    {
        if (!CanStartSession())
            return;

        sessionMessage =
            "Steam invitation joining is not implemented yet.";
    }

    private void OnGUI()
    {
        if (sessionStarted)
            return;

        GUILayout.BeginArea(
            new Rect(20, 20, 320, 340),
            GUI.skin.box);

        GUILayout.Label("DNU - Session Testing");

        GUILayout.Space(10);

        GUI.enabled = !sessionStarting;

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

        GUI.enabled = true;

        if (!string.IsNullOrEmpty(sessionMessage))
        {
            GUILayout.Space(10);
            GUILayout.Label(sessionMessage);
        }

        GUILayout.EndArea();
    }
}
