
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

[RequireComponent(typeof(NetworkObject))]
public class PlayerOwnership : NetworkBehaviour
{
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

        // Wait until the session assigns local ownership.
        SetLocalControl(false);
    }

    public override void OnNetworkSpawn()
    {
        SetLocalControl(IsOwner);
    }

    public override void OnNetworkDespawn()
    {
        SetLocalControl(false);
    }

    public void InitializeOfflinePlayer(
        bool enableAudioListener = true)
    {
        SetLocalControl(true, enableAudioListener);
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
            characterController.enabled = local;

        if (playerCamera != null)
            playerCamera.enabled = local;

        if (cameraController != null)
            cameraController.enabled = local;

        if (audioListener != null)
            audioListener.enabled =
                local && enableAudioListener;
    }
}
