
using System;
using UnityEngine;
using Steamworks;

public class SteamLobbyManager : MonoBehaviour
{
    private const int MaxPlayers = 2;

    public CSteamID CurrentLobby { get; private set; }
    public bool IsCreatingLobby => creatingLobby;
    public bool IsJoiningLobby => joiningLobby;

    public event Action<bool> LobbyCreationCompleted;
    public event Action<CSteamID> LobbyInvitationReceived;
    public event Action<bool, ulong> LobbyJoinCompleted;

    private CallResult<LobbyCreated_t> lobbyCreated;
    private CallResult<LobbyEnter_t> lobbyEntered;

    private Callback<GameLobbyJoinRequested_t> joinRequested;

    private bool creatingLobby;
    private bool joiningLobby;

    private void Start()
    {
        if (!SteamBootstrap.Initialized)
            return;

        lobbyCreated =
            CallResult<LobbyCreated_t>.Create(OnLobbyCreated);

        lobbyEntered =
            CallResult<LobbyEnter_t>.Create(OnLobbyEntered);

        joinRequested =
            Callback<GameLobbyJoinRequested_t>.Create(
                OnLobbyJoinRequested);

        Debug.Log("[DNU Lobby] Lobby manager ready.");
    }

    public bool CreateLobby()
    {
        if (!SteamBootstrap.Initialized ||
            lobbyCreated == null ||
            creatingLobby ||
            joiningLobby ||
            CurrentLobby.IsValid())
        {
            return false;
        }

        creatingLobby = true;

        SteamAPICall_t request =
            SteamMatchmaking.CreateLobby(
                ELobbyType.k_ELobbyTypeFriendsOnly,
                MaxPlayers);

        if (request == SteamAPICall_t.Invalid)
        {
            creatingLobby = false;
            return false;
        }

        lobbyCreated.Set(request);

        Debug.Log("[DNU Lobby] Creating friends-only lobby.");

        return true;
    }

    private void OnLobbyCreated(
        LobbyCreated_t result,
        bool ioFailure)
    {
        creatingLobby = false;

        if (ioFailure ||
            result.m_eResult != EResult.k_EResultOK)
        {
            Debug.LogWarning(
                "[DNU Lobby] Creation failed: " +
                result.m_eResult);

            LobbyCreationCompleted?.Invoke(false);
            return;
        }

        CurrentLobby =
            new CSteamID(result.m_ulSteamIDLobby);

        bool success =
            SteamMatchmaking.SetLobbyJoinable(
                CurrentLobby, false);

        success &= SteamMatchmaking.SetLobbyData(
            CurrentLobby,
            "Game",
            "Project-DNU");

        success &= SteamMatchmaking.SetLobbyData(
            CurrentLobby,
            "HostSteamID",
            SteamUser.GetSteamID().ToString());

        success &= SteamMatchmaking.SetLobbyData(
            CurrentLobby,
            "Version",
            Application.version);

        if (!success)
        {
            LeaveLobby();

            Debug.LogWarning(
                "[DNU Lobby] Lobby configuration failed.");

            LobbyCreationCompleted?.Invoke(false);
            return;
        }

        Debug.Log("[DNU Lobby] Created successfully.");
        Debug.Log("[DNU Lobby] Lobby ID: " + CurrentLobby);

        Debug.Log(
            "[DNU Lobby] Maximum players: " +
            SteamMatchmaking.GetLobbyMemberLimit(
                CurrentLobby));

        LobbyCreationCompleted?.Invoke(true);
    }

    public bool OpenLobby()
    {
        if (!SteamBootstrap.Initialized ||
            !CurrentLobby.IsValid())
        {
            return false;
        }

        bool success =
            SteamMatchmaking.SetLobbyJoinable(
                CurrentLobby, true);

        if (success)
        {
            Debug.Log(
                "[DNU Lobby] Lobby is ready for players.");
        }

        return success;
    }

    private void OnLobbyJoinRequested(
        GameLobbyJoinRequested_t result)
    {
        Debug.Log(
            "[DNU Lobby] Invitation accepted: " +
            result.m_steamIDLobby);

        LobbyInvitationReceived?.Invoke(
            result.m_steamIDLobby);
    }

    public bool JoinLobby(CSteamID lobbyID)
    {
        if (!SteamBootstrap.Initialized ||
            lobbyEntered == null ||
            creatingLobby ||
            joiningLobby ||
            CurrentLobby.IsValid() ||
            !lobbyID.IsValid() ||
            !lobbyID.IsLobby())
        {
            return false;
        }

        joiningLobby = true;

        SteamAPICall_t request =
            SteamMatchmaking.JoinLobby(lobbyID);

        if (request == SteamAPICall_t.Invalid)
        {
            joiningLobby = false;
            return false;
        }

        lobbyEntered.Set(request);

        Debug.Log("[DNU Lobby] Joining lobby: " + lobbyID);

        return true;
    }

    private void OnLobbyEntered(
        LobbyEnter_t result,
        bool ioFailure)
    {
        joiningLobby = false;

        if (ioFailure ||
            result.m_EChatRoomEnterResponse !=
            (uint)EChatRoomEnterResponse
                .k_EChatRoomEnterResponseSuccess)
        {
            Debug.LogWarning(
                "[DNU Lobby] Join failed: " +
                result.m_EChatRoomEnterResponse);

            LobbyJoinCompleted?.Invoke(false, 0);
            return;
        }

        CurrentLobby =
            new CSteamID(result.m_ulSteamIDLobby);

        string game = SteamMatchmaking.GetLobbyData(
            CurrentLobby, "Game");

        string version = SteamMatchmaking.GetLobbyData(
            CurrentLobby, "Version");

        string hostID = SteamMatchmaking.GetLobbyData(
            CurrentLobby, "HostSteamID");

        CSteamID owner =
            SteamMatchmaking.GetLobbyOwner(CurrentLobby);

        if (game != "Project-DNU" ||
            version != Application.version ||
            !ulong.TryParse(hostID, out ulong hostSteamID) ||
            !owner.IsValid() ||
            owner.m_SteamID != hostSteamID ||
            hostSteamID == SteamUser.GetSteamID().m_SteamID)
        {
            Debug.LogWarning(
                "[DNU Lobby] Invalid or incompatible lobby.");

            LeaveLobby();

            LobbyJoinCompleted?.Invoke(false, 0);
            return;
        }

        Debug.Log("[DNU Lobby] Joined successfully.");
        Debug.Log("[DNU Lobby] Lobby ID: " + CurrentLobby);
        Debug.Log("[DNU Lobby] Host Steam ID: " + hostSteamID);

        LobbyJoinCompleted?.Invoke(true, hostSteamID);
    }

    public bool OpenInviteDialog()
    {
        if (!SteamBootstrap.Initialized ||
            !CurrentLobby.IsValid() ||
            !SteamUtils.IsOverlayEnabled())
        {
            return false;
        }

        SteamFriends.ActivateGameOverlayInviteDialog(
            CurrentLobby);

        return true;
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

        Debug.Log("[DNU Lobby] Left lobby.");
    }

    private void OnDestroy()
    {
        joinRequested?.Dispose();
        lobbyCreated?.Dispose();
        lobbyEntered?.Dispose();

        LeaveLobby();
    }
}
