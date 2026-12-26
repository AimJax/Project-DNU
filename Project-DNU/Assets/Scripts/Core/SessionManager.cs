
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;
using Unity.Netcode.Components;
using Netcode.Transports;
using Steamworks;

public class SessionManager : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private NetworkManager networkManager;
    [SerializeField] private GameObject playerPrefab;
    [SerializeField] private SteamLobbyManager steamLobbyManager;

    private const int MaxOnlinePlayers = 2;
    private const float ConnectionTimeout = 30f;

    private bool sessionStarted;
    private bool sessionStarting;
    private bool joiningOnline;
    private bool connectingClient;

    private float connectionDeadline;
    private string sessionMessage = "";
    private string lobbyIDInput = "";

    private void Awake()
    {
        networkManager.ConnectionApprovalCallback +=
            ApproveConnection;

        networkManager.OnClientConnectedCallback +=
            OnClientConnected;

        networkManager.OnClientDisconnectCallback +=
            OnClientDisconnected;

        if (steamLobbyManager != null)
        {
            steamLobbyManager.LobbyCreationCompleted +=
                OnLobbyCreationCompleted;

            steamLobbyManager.LobbyInvitationReceived +=
                OnLobbyInvitationReceived;

            steamLobbyManager.LobbyJoinCompleted +=
                OnLobbyJoinCompleted;
        }
    }

    private void Update()
    {
        if (connectingClient &&
            Time.realtimeSinceStartup >= connectionDeadline)
        {
            FailClientConnection("Connection timed out.");
        }
    }

    private void OnDestroy()
    {
        if (networkManager != null)
        {
            networkManager.ConnectionApprovalCallback -=
                ApproveConnection;

            networkManager.OnClientConnectedCallback -=
                OnClientConnected;

            networkManager.OnClientDisconnectCallback -=
                OnClientDisconnected;
        }

        if (steamLobbyManager != null)
        {
            steamLobbyManager.LobbyCreationCompleted -=
                OnLobbyCreationCompleted;

            steamLobbyManager.LobbyInvitationReceived -=
                OnLobbyInvitationReceived;

            steamLobbyManager.LobbyJoinCompleted -=
                OnLobbyJoinCompleted;
        }
    }

    private bool CanStartSession()
    {
        return !sessionStarted &&
               !sessionStarting &&
               !networkManager.IsListening &&
               !networkManager.ShutdownInProgress;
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

    private SteamNetworkingSocketsTransport GetSteamTransport()
    {
        return networkManager.GetComponent<
            SteamNetworkingSocketsTransport>();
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
            GetSteamTransport();

        if (steamTransport == null)
        {
            sessionMessage = "Steam transport is missing.";

            Debug.LogError("[DNU Session] " + sessionMessage);
            return;
        }

        networkManager.NetworkConfig.NetworkTransport =
            steamTransport;

        steamTransport.ConnectToSteamID = 0;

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
        if (!sessionStarting || joiningOnline)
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

        if (string.IsNullOrWhiteSpace(lobbyIDInput))
        {
            sessionMessage =
                "Accept a Steam invitation or enter a lobby ID.";
            return;
        }

        if (!ulong.TryParse(
            lobbyIDInput.Trim(), out ulong lobbyID))
        {
            sessionMessage = "Invalid Steam lobby ID.";
            return;
        }

        JoinOnlineLobby(new CSteamID(lobbyID));
    }

    private void OnLobbyInvitationReceived(CSteamID lobbyID)
    {
        if (!CanStartSession())
        {
            Debug.LogWarning(
                "[DNU Session] Invitation ignored: " +
                "a session is already active.");
            return;
        }

        JoinOnlineLobby(lobbyID);
    }

    private void JoinOnlineLobby(CSteamID lobbyID)
    {
        if (!CanStartSession())
            return;

        if (!SteamBootstrap.Initialized ||
            steamLobbyManager == null ||
            GetSteamTransport() == null)
        {
            sessionMessage =
                "Steam networking is unavailable.";
            return;
        }

        sessionStarting = true;
        joiningOnline = true;
        sessionMessage = "Joining Steam lobby...";

        if (!steamLobbyManager.JoinLobby(lobbyID))
        {
            FailClientConnection(
                "Unable to join Steam lobby.");
        }
    }

    private void OnLobbyJoinCompleted(
        bool success,
        ulong hostSteamID)
    {
        if (!sessionStarting || !joiningOnline)
            return;

        if (!success || hostSteamID == 0)
        {
            FailClientConnection("Steam lobby join failed.");
            return;
        }

        SteamNetworkingSocketsTransport steamTransport =
            GetSteamTransport();

        if (steamTransport == null)
        {
            FailClientConnection("Steam transport is missing.");
            return;
        }

        steamTransport.ConnectToSteamID = hostSteamID;

        networkManager.NetworkConfig.NetworkTransport =
            steamTransport;

        sessionMessage = "Connecting to Steam host...";

        connectingClient = true;

        connectionDeadline =
            Time.realtimeSinceStartup + ConnectionTimeout;

        Debug.Log(
            "[DNU Session] Connecting to host: " +
            hostSteamID);

        if (!networkManager.StartClient())
        {
            FailClientConnection(
                "Unable to start network client.");
        }
    }

    private void OnClientConnected(ulong clientID)
    {
        Debug.Log(
            "[DNU Session] Network client connected: " +
            clientID);

        if (!joiningOnline ||
            clientID != networkManager.LocalClientId)
        {
            return;
        }

        connectingClient = false;
        joiningOnline = false;
        sessionStarting = false;
        sessionStarted = true;
        sessionMessage = "";

        Debug.Log(
            "[DNU Session] Steam online client connected.");
    }

    private void OnClientDisconnected(ulong clientID)
    {
        Debug.Log(
            "[DNU Session] Network client disconnected: " +
            clientID);

        if (networkManager.IsHost)
            return;

        if (joiningOnline ||
            (sessionStarted &&
             clientID == networkManager.LocalClientId))
        {
            string reason = networkManager.DisconnectReason;

            FailClientConnection(
                string.IsNullOrEmpty(reason)
                    ? "Disconnected from Steam host."
                    : reason);
        }
    }

    private void FailClientConnection(string message)
    {
        connectingClient = false;
        joiningOnline = false;
        sessionStarting = false;
        sessionStarted = false;

        sessionMessage = message;

        if (networkManager.IsListening &&
            !networkManager.ShutdownInProgress)
        {
            networkManager.Shutdown();
        }

        if (steamLobbyManager != null)
        {
            steamLobbyManager.LeaveLobby();
        }

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        Debug.LogWarning("[DNU Session] " + message);
    }

    private void OnGUI()
    {
        if (sessionStarted)
            return;

        GUILayout.BeginArea(
            new Rect(20, 20, 320, 420),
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

        GUILayout.Space(5);
        GUILayout.Label("Steam Lobby ID (optional)");

        lobbyIDInput = GUILayout.TextField(
            lobbyIDInput, 20);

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
