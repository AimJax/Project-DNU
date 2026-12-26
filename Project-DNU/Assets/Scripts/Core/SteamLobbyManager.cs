
using System;
using UnityEngine;
using Steamworks;

public class SteamLobbyManager : MonoBehaviour
{
    private const int MaxPlayers = 2;

    public CSteamID CurrentLobby { get; private set; }
    public bool IsCreatingLobby => creatingLobby;

    public event Action<bool> LobbyCreationCompleted;

    private CallResult<LobbyCreated_t> lobbyCreated;
    private bool creatingLobby;

    private void Start()
    {
        if (!SteamBootstrap.Initialized)
            return;

        lobbyCreated =
            CallResult<LobbyCreated_t>.Create(OnLobbyCreated);

        Debug.Log("[DNU Lobby] Lobby manager ready.");
    }

    public bool CreateLobby()
    {
        if (!SteamBootstrap.Initialized ||
            lobbyCreated == null ||
            creatingLobby ||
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
        lobbyCreated?.Dispose();
        LeaveLobby();
    }
}
