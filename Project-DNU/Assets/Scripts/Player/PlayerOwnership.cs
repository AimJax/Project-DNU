
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

[RequireComponent(typeof(NetworkObject))]
public class PlayerOwnership : NetworkBehaviour
{
    // Includes remote replicas: only owners simulate movement, but all
    // enabled character bodies must block their counterparts.
    private static readonly HashSet<PlayerOwnership> activePlayers = new HashSet<PlayerOwnership>();
    public static IReadOnlyCollection<PlayerOwnership> ActivePlayers => activePlayers;
    public CharacterController BodyController => characterController;

    private void OnEnable() => activePlayers.Add(this);
    private void OnDisable() => activePlayers.Remove(this);

    private PlayerInput playerInput;
    private PlayerMovement playerMovement;
    private CharacterController characterController;
    private Camera playerCamera;
    private ThirdPersonCamera cameraController;
    private AudioListener audioListener;

    private void Awake()
    {
        playerInput = GetComponent<PlayerInput>();
        playerMovement = GetComponent<PlayerMovement>();
        characterController = GetComponent<CharacterController>();

        playerCamera = GetComponentInChildren<Camera>(true);

        cameraController =
            GetComponentInChildren<ThirdPersonCamera>(true);

        audioListener =
            GetComponentInChildren<AudioListener>(true);

        SetLocalControl(false);
    }

    public override void OnNetworkSpawn()
    {
        SetLocalControl(IsOwner);
    }

    public override void OnNetworkDespawn()
    {
        SetLocalControl(false);
        if (characterController != null) characterController.enabled = false;
    }

    public override void OnGainedOwnership()
    {
        base.OnGainedOwnership();
        SetLocalControl(true);
    }

    public override void OnLostOwnership()
    {
        SetLocalControl(false);
        base.OnLostOwnership();
    }

    public void InitializeOfflinePlayer(
        bool enableAudioListener = true)
    {
        SetLocalControl(true, enableAudioListener);
    }

    public void InitializeCouchPlayer(
        string controlScheme,
        Rect viewport,
        bool enableAudioListener,
        params InputDevice[] devices)
    {
        // Prevent automatic switching between devices.
        playerInput.neverAutoSwitchControlSchemes = true;

        SetLocalControl(true, enableAudioListener);

        // Assign only the intended devices to this player.
        playerInput.SwitchCurrentControlScheme(
            controlScheme, devices);

        // Assign this player's portion of the screen.
        playerCamera.rect = viewport;
    }

    private void SetLocalControl(
        bool local,
        bool enableAudioListener = true)
    {
        if (playerInput != null)
            playerInput.enabled = local;

        if (playerMovement != null)
            playerMovement.enabled = local;

        if (characterController != null)
            // Remote replicas remain solid; only the owner runs movement.
            characterController.enabled = local || IsSpawned;

        if (playerCamera != null)
            playerCamera.enabled = local;

        if (cameraController != null)
            cameraController.enabled = local;

        if (audioListener != null)
            audioListener.enabled =
                local && enableAudioListener;
    }
}
