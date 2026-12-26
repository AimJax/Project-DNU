
using UnityEngine;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Netcode.Transports;

[RequireComponent(typeof(NetworkManager))]
public class NetworkTransportSelector : MonoBehaviour
{
    [Header("Transport Selection")]
    [SerializeField] private bool useSteamTransport = true;

    private void Start()
    {
        NetworkManager manager =
            GetComponent<NetworkManager>();

        if (manager.IsListening)
        {
            Debug.LogError(
                "[DNU Network] Session already running.");
            return;
        }

        NetworkTransport selectedTransport;

        if (useSteamTransport)
        {
            if (!SteamBootstrap.Initialized)
            {
                Debug.LogWarning(
                    "[DNU Network] Steam is unavailable.");
                return;
            }

            selectedTransport =
                GetComponent<SteamNetworkingSocketsTransport>();
        }
        else
        {
            selectedTransport =
                GetComponent<UnityTransport>();
        }

        if (selectedTransport == null)
        {
            Debug.LogError(
                "[DNU Network] Required transport is missing.");
            return;
        }

        manager.NetworkConfig.NetworkTransport =
            selectedTransport;

        Debug.Log(
            "[DNU Network] Active transport: " +
            manager.NetworkConfig.NetworkTransport
                .GetType().Name);
    }
}
