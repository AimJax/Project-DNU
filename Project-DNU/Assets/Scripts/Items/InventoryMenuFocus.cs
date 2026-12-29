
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

    private sealed class MenuState
    {
        public readonly Dictionary<PlayerInput, Menu>
            openedMenus = new();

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

    public static bool Open(
        PlayerInput player,
        Menu menu)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return false;

        state.openedMenus[player] = menu;

        RefreshCursor();

        return true;
    }

    public static bool IsOpen(
        PlayerInput player,
        Menu menu)
    {
        if (player == null)
            return false;

        return state.openedMenus.TryGetValue(
            player,
            out Menu current
        ) && current == menu;
    }

    public static void Close(
        PlayerInput player,
        Menu menu)
    {
        if (ReferenceEquals(player, null))
            return;

        if (state.openedMenus.TryGetValue(
            player,
            out Menu current) &&
            current == menu)
        {
            state.openedMenus.Remove(player);
        }

        RefreshCursor();
    }

    public static void CloseAll(Menu menu)
    {
        state.removeQueue.Clear();

        foreach (var entry in state.openedMenus)
        {
            if (entry.Value == menu)
            {
                state.removeQueue.Add(entry.Key);
            }
        }

        foreach (PlayerInput player in
                 state.removeQueue)
        {
            state.openedMenus.Remove(player);
        }

        RefreshCursor();
    }

    public static void RefreshCursor()
    {
        state.removeQueue.Clear();

        bool needsCursor = false;

        foreach (var entry in state.openedMenus)
        {
            PlayerInput player = entry.Key;

            if (player == null ||
                !PlayerInteraction.CanControlPlayer(player))
            {
                state.removeQueue.Add(player);
                continue;
            }

            if (player.currentControlScheme ==
                "KeyboardMouse")
            {
                needsCursor = true;
            }
        }

        foreach (PlayerInput player in
                 state.removeQueue)
        {
            state.openedMenus.Remove(player);
        }

        if (needsCursor)
        {
            if (!state.cursorCaptured)
            {
                state.previousCursorLock =
                    Cursor.lockState;

                state.previousCursorVisible =
                    Cursor.visible;

                state.cursorCaptured = true;
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else if (state.cursorCaptured)
        {
            Cursor.lockState =
                state.previousCursorLock;

            Cursor.visible =
                state.previousCursorVisible;

            state.cursorCaptured = false;
        }
    }
}
