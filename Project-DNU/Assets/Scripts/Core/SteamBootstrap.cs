
using UnityEngine;
using Steamworks;
using Unity.Scripting.LifecycleManagement;

[NoAutoStaticsCleanup]
public class SteamBootstrap : MonoBehaviour
{
    public static bool Initialized { get; private set; }

    private void Awake()
    {
        try
        {
            Initialized = SteamAPI.Init();

            if (!Initialized)
            {
                Debug.LogWarning(
                    "[DNU Steam] Initialization failed.");
                return;
            }

            Debug.Log(
                "[DNU Steam] Initialized successfully.");

            Debug.Log(
                "[DNU Steam] Account: " +
                SteamFriends.GetPersonaName());

            Debug.Log(
                "[DNU Steam] Steam ID: " +
                SteamUser.GetSteamID());

            Debug.Log(
                "[DNU Steam] App ID: " +
                SteamUtils.GetAppID());
        }
        catch (System.Exception exception)
        {
            Initialized = false;

            Debug.LogError(
                "[DNU Steam] " + exception.Message);
        }
    }

    private void Update()
    {
        if (Initialized)
        {
            SteamAPI.RunCallbacks();
        }
    }

    private void OnDestroy()
    {
        if (Initialized)
        {
            SteamAPI.Shutdown();
            Initialized = false;
        }
    }
}
