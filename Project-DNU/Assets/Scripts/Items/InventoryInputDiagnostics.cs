
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public class InventoryInputDiagnostics : MonoBehaviour
{
    private readonly Dictionary<PlayerInput, string>
        previousStates = new();

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        GameObject system =
            new GameObject("Inventory Input Diagnostics");

        DontDestroyOnLoad(system);

        system.AddComponent<InventoryInputDiagnostics>();
    }

    private void Update()
    {
        foreach (PlayerInput player in PlayerInput.all)
        {
            if (player == null)
                continue;

            string state =
                $"Player: {player.gameObject.name} | " +
                $"Scheme: {player.currentControlScheme} | " +
                $"CanControl: " +
                $"{PlayerInteraction.CanControlPlayer(player)} | " +
                $"ActionMap: {player.currentActionMap?.name}";

            foreach (InputDevice device in player.devices)
            {
                state += $" | Device: {device.name}";

                if (device is Gamepad pad)
                {
                    state +=
                        $" | View: {pad.selectButton.isPressed}" +
                        $" | ViewFrame: {pad.selectButton.wasPressedThisFrame}" +
                        $" | DPad Left: {pad.dpad.left.isPressed}" +
                        $" | DPad Right: {pad.dpad.right.isPressed}";
                }
            }

            if (!previousStates.TryGetValue(
                player, out string previous) ||
                previous != state)
            {
                previousStates[player] = state;

                Debug.Log(
                    "[DNU Input Test] " + state
                );
            }
        }
    }
}
