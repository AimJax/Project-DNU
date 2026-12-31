using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(-100)]
public class PlayerInteraction : MonoBehaviour
{
    private const float SearchRadius = 5f;

    private readonly Collider[] nearbyColliders =
        new Collider[64];

    private readonly List<(
        PlayerInput player,
        IInteractable target)> focusedTargets = new();

    public static bool OnlineSession
    {
        get
        {
            var manager = NetworkManager.Singleton;

            return manager != null &&
                   (manager.IsListening ||
                    manager.ShutdownInProgress);
        }
    }

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InitializeSystem()
    {
        GameObject system = new GameObject(
            "Universal Interaction System"
        );

        DontDestroyOnLoad(system);

        system.AddComponent<PlayerInteraction>();
    }

    public static bool HasLocalControl(PlayerInput player)
    {
        if (player == null ||
            !player.isActiveAndEnabled ||
            !player.inputIsActive)
            return false;

        if (player.GetComponent<PlayerOwnership>() == null)
            return false;

        NetworkObject playerObject =
            player.GetComponent<NetworkObject>();

        if (playerObject == null)
            return false;

        var manager = NetworkManager.Singleton;

        if (manager != null &&
            manager.ShutdownInProgress)
            return false;

        if (OnlineSession)
        {
            return playerObject.IsSpawned &&
                   playerObject.IsOwner;
        }

        return !playerObject.IsSpawned;
    }

    public static bool CanControlPlayer(PlayerInput player)
    {
        if (!HasLocalControl(player))
            return false;

        if (InventoryMenuFocus.IsGameplayBlocked(player))
            return true;

        return player.currentActionMap != null &&
               player.currentActionMap.name == "Gameplay";
    }

    private bool InteractionPressed(PlayerInput player)
    {
        bool usingGamepad =
            player.currentControlScheme == "Gamepad";

        foreach (InputDevice device in player.devices)
        {
            if (!usingGamepad &&
                device is Keyboard keyboard &&
                keyboard.eKey.wasPressedThisFrame)
                return true;

            if (usingGamepad &&
                device is Gamepad gamepad &&
                gamepad.buttonWest.wasPressedThisFrame)
                return true;
        }

        return false;
    }

    internal IInteractable FindNearestInteractable(
        PlayerInput player)
    {
        Vector3 position = player.transform.position;

        int count = Physics.OverlapSphereNonAlloc(
            position,
            SearchRadius,
            nearbyColliders,
            Physics.AllLayers,
            QueryTriggerInteraction.Collide
        );

        Collider[] results = nearbyColliders;

        if (count == nearbyColliders.Length)
        {
            results = Physics.OverlapSphere(
                position,
                SearchRadius,
                Physics.AllLayers,
                QueryTriggerInteraction.Collide
            );

            count = results.Length;
        }

        IInteractable nearest = null;

        float nearestDistance =
            float.PositiveInfinity;

        for (int i = 0; i < count; i++)
        {
            Collider collider = results[i];

            if (collider == null)
                continue;

            IInteractable target =
                collider.GetComponentInParent<IInteractable>();

            if (target == null)
                continue;

            if (target is not MonoBehaviour behaviour ||
                behaviour == null ||
                !behaviour.isActiveAndEnabled)
                continue;

            if (!target.CanInteract(player.transform))
                continue;

            Transform point = target.InteractionPoint;

            if (point == null)
                continue;

            float distance =
                (position - point.position).sqrMagnitude;

            if (distance < nearestDistance)
            {
                nearest = target;
                nearestDistance = distance;
            }
        }

        return nearest;
    }

    private void Update()
    {
        focusedTargets.Clear();

        foreach (PlayerInput player in PlayerInput.all)
        {
            if (!CanControlPlayer(player))
                continue;

            if (InventoryMenuFocus.IsGameplayBlocked(player))
                continue;

            IInteractable target =
                FindNearestInteractable(player);

            if (target == null)
                continue;

            if (InteractionPressed(player))
            {
                target.Interact(player);
            }

            focusedTargets.Add((player, target));
        }
    }

    private void OnGUI()
    {
        foreach (var entry in focusedTargets)
        {
            if (!CanControlPlayer(entry.player))
                continue;

            if (InventoryMenuFocus.IsGameplayBlocked(
                entry.player))
                continue;

            if (entry.target is not MonoBehaviour behaviour ||
                behaviour == null ||
                !behaviour.isActiveAndEnabled)
                continue;

            if (!entry.target.CanInteract(
                entry.player.transform))
                continue;

            // Floating prompt for item pickups.

            if (entry.target is NetworkItemPickup pickup)
            {
                InteractionPrompt.DrawPickup(
                    entry.player,
                    pickup
                );

                continue;
            }

            // Preserve original prompts for doors and chests.

            InteractionPrompt.Draw(
                entry.player,
                entry.target.GetInteractionPrompt()
            );
        }
    }
}