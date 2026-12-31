using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Scripting.LifecycleManagement;

[NoAutoStaticsCleanup]
public static class InventoryMenuFocus
{
    public enum Menu
    {
        Inventory,
        Chest
    }

    private sealed class PlayerMenuState
    {
        public Menu? menu;
        public InputActionMap previousActionMap;
        public int closedFrame;
    }

    private sealed class MenuState
    {
        public readonly Dictionary<PlayerInput, PlayerMenuState>
            players = new();

        public readonly List<PlayerInput>
            removeQueue = new();

        public bool cursorCaptured;
        public bool previousCursorVisible;
        public CursorLockMode previousCursorLock;
    }

    [NoAutoStaticsCleanup]
    private static MenuState state = new();

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        state = new();
    }

    public static bool IsGameplayBlocked(PlayerInput player)
    {
        return player != null &&
               state.players.ContainsKey(player) &&
               player.currentActionMap == null;
    }

    public static bool Open(PlayerInput player, Menu menu)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return false;

        if (!state.players.TryGetValue(player, out var entry))
        {
            InputActionMap gameplay = player.currentActionMap;

            if (gameplay == null ||
                gameplay.name != "Gameplay")
                return false;

            entry = new PlayerMenuState
            {
                previousActionMap = gameplay
            };

            state.players.Add(player, entry);

            // Disable gameplay without unpairing devices.
            player.currentActionMap = null;
        }

        entry.menu = menu;
        entry.closedFrame = -1;

        RefreshCursor();

        return true;
    }

    public static bool IsOpen(PlayerInput player, Menu menu)
    {
        if (player == null)
            return false;

        return state.players.TryGetValue(player, out var entry) &&
               entry.menu == menu;
    }

    public static void Close(PlayerInput player, Menu menu)
    {
        if (ReferenceEquals(player, null))
            return;

        if (state.players.TryGetValue(player, out var entry) &&
            entry.menu == menu)
        {
            entry.menu = null;
            entry.closedFrame = Time.frameCount;
        }

        RefreshCursor();
    }

    public static void CloseAll(Menu menu)
    {
        foreach (var entry in state.players)
        {
            if (entry.Value.menu == menu)
            {
                entry.Value.menu = null;
                entry.Value.closedFrame = Time.frameCount;
            }
        }

        RefreshCursor();
    }

    private static bool MenuControlsReleased(PlayerInput player)
    {
        foreach (InputDevice device in player.devices)
        {
            if (device is Keyboard keyboard)
            {
                if (keyboard.iKey.isPressed ||
                    keyboard.eKey.isPressed ||
                    keyboard.escapeKey.isPressed)
                    return false;
            }

            if (device is Mouse mouse)
            {
                if (mouse.leftButton.isPressed ||
                    mouse.rightButton.isPressed)
                    return false;
            }

            if (device is Gamepad gamepad)
            {
                if (gamepad.buttonSouth.isPressed ||
                    gamepad.buttonEast.isPressed ||
                    gamepad.buttonWest.isPressed ||
                    gamepad.buttonNorth.isPressed ||
                    gamepad.selectButton.isPressed ||
                    gamepad.startButton.isPressed ||
                    gamepad.dpad.ReadValue().sqrMagnitude > 0.01f)
                    return false;
            }
        }

        return true;
    }

    private static bool HasKeyboardGameplay()
    {
        foreach (PlayerInput player in PlayerInput.all)
        {
            if (!PlayerInteraction.HasLocalControl(player))
                continue;

            if (player.currentControlScheme != "KeyboardMouse")
                continue;

            if (player.currentActionMap == null)
                continue;

            if (player.currentActionMap.name == "Gameplay")
                return true;
        }

        return false;
    }

    private static bool HasLocalPlayer()
    {
        foreach (PlayerInput player in PlayerInput.all)
        {
            if (PlayerInteraction.HasLocalControl(player))
                return true;
        }

        return false;
    }

    public static void RefreshCursor()
    {
        state.removeQueue.Clear();

        bool needsCursor = false;
        bool keyboardReturning = false;

        foreach (var pair in state.players)
        {
            PlayerInput player = pair.Key;
            PlayerMenuState entry = pair.Value;

            if (player == null ||
                !PlayerInteraction.HasLocalControl(player))
            {
                state.removeQueue.Add(player);
                continue;
            }

            if (player.currentActionMap != null)
            {
                state.removeQueue.Add(player);
                continue;
            }

            bool keyboardMode =
                player.currentControlScheme == "KeyboardMouse";

            if (entry.menu.HasValue)
            {
                if (keyboardMode)
                {
                    needsCursor = true;
                }

                continue;
            }

            // Wait until menu buttons are released before
            // restoring the gameplay action map.
            if (Time.frameCount <= entry.closedFrame ||
                !MenuControlsReleased(player))
            {
                if (keyboardMode)
                {
                    keyboardReturning = true;
                }

                continue;
            }

            player.currentActionMap = entry.previousActionMap;

            state.removeQueue.Add(player);
        }

        foreach (PlayerInput player in state.removeQueue)
        {
            state.players.Remove(player);
        }

        // A local keyboard player still has a menu open.
        if (needsCursor)
        {
            if (!state.cursorCaptured)
            {
                state.previousCursorLock = Cursor.lockState;
                state.previousCursorVisible = Cursor.visible;
                state.cursorCaptured = true;
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            return;
        }

        if (!state.cursorCaptured)
            return;

        // Restore gameplay cursor immediately, then repeat
        // until the closing input has been released.
        if (keyboardReturning || HasKeyboardGameplay())
        {
            if (!Application.isFocused)
                return;

            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;

            if (!keyboardReturning)
            {
                state.cursorCaptured = false;
            }

            return;
        }

        // If the session ended, leave the cursor available
        // for the session selection menu.
        if (!HasLocalPlayer())
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else
        {
            Cursor.lockState = state.previousCursorLock;
            Cursor.visible = state.previousCursorVisible;
        }

        state.cursorCaptured = false;
    }
}