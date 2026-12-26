
using UnityEngine;
using Steamworks;

public class SteamLobbyManager : MonoBehaviour
{
    private const int MaxPlayers = 2;

    public CSteamID CurrentLobby { get; private set; }

    private CallResult<LobbyCreated_t> lobbyCreated;
    private bool creatingLobby;
    private string status = "Ready";

    private void Start()
    {
        if (!SteamBootstrap.Initialized)
        {
            status = "Steam unavailable";
            return;
        }

        lobbyCreated =
            CallResult<LobbyCreated_t>.Create(OnLobbyCreated);

        Debug.Log("[DNU Lobby] Lobby manager ready.");
    }

    public void CreateLobby()
    {
        if (!SteamBootstrap.Initialized ||
            lobbyCreated == null ||
            creatingLobby ||
            CurrentLobby.IsValid())
        {
            return;
        }

        creatingLobby = true;
        status = "Creating lobby...";

        SteamAPICall_t request = SteamMatchmaking.CreateLobby(
            ELobbyType.k_ELobbyTypeFriendsOnly,
            MaxPlayers);

        if (request == SteamAPICall_t.Invalid)
        {
            creatingLobby = false;
            status = "Lobby request failed.";
            return;
        }

        lobbyCreated.Set(request);

        Debug.Log("[DNU Lobby] Creating friends-only lobby.");
    }

    private void OnLobbyCreated(
        LobbyCreated_t result,
        bool ioFailure)
    {
        creatingLobby = false;

        if (ioFailure ||
            result.m_eResult != EResult.k_EResultOK)
        {
            status = "Lobby creation failed.";

            Debug.LogWarning(
                "[DNU Lobby] Creation failed: " +
                result.m_eResult);

            return;
        }

        CurrentLobby = new CSteamID(
            result.m_ulSteamIDLobby);

        bool metadataSaved =
            SteamMatchmaking.SetLobbyData(
                CurrentLobby,
                "Game",
                "Project-DNU");

        metadataSaved &= SteamMatchmaking.SetLobbyData(
            CurrentLobby,
            "HostSteamID",
            SteamUser.GetSteamID().ToString());

        metadataSaved &= SteamMatchmaking.SetLobbyData(
            CurrentLobby,
            "Version",
            Application.version);

        if (!metadataSaved)
        {
            LeaveLobby();
            status = "Lobby metadata failed.";

            Debug.LogWarning(
                "[DNU Lobby] Metadata setup failed.");

            return;
        }

        status = "Lobby created successfully.";

        Debug.Log(
            "[DNU Lobby] Created successfully.");

        Debug.Log(
            "[DNU Lobby] Lobby ID: " +
            CurrentLobby);

        Debug.Log(
            "[DNU Lobby] Host: " +
            SteamFriends.GetPersonaName());

        Debug.Log(
            "[DNU Lobby] Maximum players: " +
            SteamMatchmaking.GetLobbyMemberLimit(
                CurrentLobby));

        Debug.Log(
            "[DNU Lobby] Current members: " +
            SteamMatchmaking.GetNumLobbyMembers(
                CurrentLobby));
    }

    public void LeaveLobby()
    {
        if (!CurrentLobby.IsValid())
            return;

        if (SteamBootstrap.Initialized)
        {
            SteamMatchmaking.LeaveLobby(CurrentLobby);
        }

        CurrentLobby = CSteamID.Nil;
        status = "Lobby closed.";

        Debug.Log("[DNU Lobby] Left lobby.");
    }

    private void OnDestroy()
    {
        lobbyCreated?.Dispose();
        LeaveLobby();
    }

    private void OnGUI()
    {
        GUILayout.BeginArea(
            new Rect(Screen.width - 300, 20, 280, 220),
            GUI.skin.box);

        GUILayout.Label("DNU - Steam Lobby Testing");

        GUILayout.Space(10);

        GUI.enabled =
            SteamBootstrap.Initialized &&
            !creatingLobby &&
            !CurrentLobby.IsValid();

        if (GUILayout.Button(
            "Create Steam Lobby",
            GUILayout.Height(40)))
        {
            CreateLobby();
        }

        GUI.enabled = CurrentLobby.IsValid();

        if (GUILayout.Button(
            "Leave Steam Lobby",
            GUILayout.Height(40)))
        {
            LeaveLobby();
        }

        GUI.enabled = true;

        GUILayout.Space(10);
        GUILayout.Label(status);

        if (CurrentLobby.IsValid())
        {
            GUILayout.Label(
                "Lobby ID: " + CurrentLobby);
        }

        GUILayout.EndArea();
    }
}
