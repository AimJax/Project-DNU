
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Scripting.LifecycleManagement;

public class ChestUI : MonoBehaviour
{
    [NoAutoStaticsCleanup]
    private static ChestUI instance;

    private readonly Dictionary<PlayerInput, NetworkChest>
        openedChests = new();

    private readonly List<PlayerInput>
        closeQueue = new();

    private bool cursorCaptured;
    private bool previousCursorVisible;
    private CursorLockMode previousCursorLock;

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        GameObject system = new GameObject("Chest UI");

        DontDestroyOnLoad(system);

        instance = system.AddComponent<ChestUI>();
    }

    public static void Open(
        PlayerInput player,
        NetworkChest chest)
    {
        if (instance == null ||
            player == null ||
            chest == null)
            return;

        if (instance.openedChests.TryGetValue(
            player, out var current) &&
            current == chest)
        {
            instance.openedChests.Remove(player);
            instance.UpdateCursor();
            return;
        }

        instance.openedChests[player] = chest;
        instance.UpdateCursor();
    }

    private void UpdateCursor()
    {
        bool needsCursor = false;

        foreach (var entry in openedChests)
        {
            if (entry.Key != null &&
                entry.Key.currentControlScheme ==
                "KeyboardMouse")
            {
                needsCursor = true;
                break;
            }
        }

        if (needsCursor)
        {
            if (!cursorCaptured)
            {
                previousCursorLock = Cursor.lockState;
                previousCursorVisible = Cursor.visible;
                cursorCaptured = true;
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else
        {
            RestoreCursor();
        }
    }

    private void RestoreCursor()
    {
        if (!cursorCaptured)
            return;

        Cursor.lockState = previousCursorLock;
        Cursor.visible = previousCursorVisible;

        cursorCaptured = false;
    }

    private void OnDisable()
    {
        RestoreCursor();
    }

    private void Update()
    {
        closeQueue.Clear();

        foreach (var entry in openedChests)
        {
            PlayerInput player = entry.Key;
            NetworkChest chest = entry.Value;

            if (player == null ||
                chest == null ||
                !PlayerInteraction.CanControlPlayer(player) ||
                !chest.CanInteract(player.transform))
            {
                closeQueue.Add(player);
                continue;
            }

            foreach (InputDevice device in player.devices)
            {
                if (device is Keyboard keyboard &&
                    keyboard.escapeKey.wasPressedThisFrame)
                {
                    closeQueue.Add(player);
                    break;
                }

                if (device is Gamepad gamepad &&
                    gamepad.buttonEast.wasPressedThisFrame)
                {
                    closeQueue.Add(player);
                    break;
                }
            }
        }

        foreach (PlayerInput player in closeQueue)
        {
            openedChests.Remove(player);
        }

        UpdateCursor();
    }

    private void OnGUI()
    {
        closeQueue.Clear();

        foreach (var entry in openedChests)
        {
            if (entry.Key == null ||
                entry.Value == null)
                continue;

            DrawChest(entry.Key, entry.Value);
        }

        foreach (PlayerInput player in closeQueue)
        {
            openedChests.Remove(player);
        }

        UpdateCursor();
    }

    private void DrawChest(
        PlayerInput player,
        NetworkChest chest)
    {
        Camera cam = player.camera;

        if (cam == null || !cam.enabled)
            return;

        Rect viewport = cam.pixelRect;

        float width = Mathf.Min(
            800f, viewport.width * 0.95f);

        float height = Mathf.Min(
            480f, viewport.height * 0.9f);

        float x = viewport.x +
            (viewport.width - width) / 2f;

        float y = Screen.height -
            viewport.yMax +
            (viewport.height - height) / 2f;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        GUI.BeginGroup(
            new Rect(x, y, width, height));

        GUI.Box(
            new Rect(0, 0, width, height), "");

        GUIStyle title =
            new GUIStyle(GUI.skin.label);

        title.fontSize = 20;
        title.fontStyle = FontStyle.Bold;
        title.alignment = TextAnchor.MiddleCenter;

        GUI.Label(
            new Rect(0, 5, width, 35),
            chest.chestName.ToUpper(),
            title
        );

        float panelWidth = (width - 30f) / 2f;

        GUI.Label(
            new Rect(10, 45, panelWidth, 25),
            "CHEST"
        );

        GUI.Label(
            new Rect(
                panelWidth + 20, 45,
                panelWidth, 25),
            "YOUR INVENTORY"
        );

        DrawSlots(
            new Rect(
                10, 75,
                panelWidth, height - 125),
            chest.Storage,
            chest.maxSlots,
            player,
            chest,
            true
        );

        DrawSlots(
            new Rect(
                panelWidth + 20, 75,
                panelWidth, height - 125),
            inventory,
            inventory != null
                ? inventory.maxSlots : 20,
            player,
            chest,
            false
        );

        if (GUI.Button(
            new Rect(
                width / 2f - 70,
                height - 40,
                140, 30),
            "Close"))
        {
            closeQueue.Add(player);
        }

        GUI.EndGroup();
    }

    private void DrawSlots(
        Rect area,
        PlayerInventory inventory,
        int maxSlots,
        PlayerInput player,
        NetworkChest chest,
        bool taking)
    {
        GUI.BeginGroup(area);

        int columns = 4;

        int rows = Mathf.Max(
            1,
            Mathf.CeilToInt(maxSlots / 4f)
        );

        float gap = 4f;

        float size = Mathf.Min(
            (area.width - gap * 3f) / columns,
            (area.height - gap * (rows - 1)) / rows
        );

        if (size <= 0f)
        {
            GUI.EndGroup();
            return;
        }

        GUIStyle style =
            new GUIStyle(GUI.skin.button);

        style.wordWrap = true;
        style.fontSize = 11;

        for (int i = 0; i < maxSlots; i++)
        {
            int column = i % columns;
            int row = i / columns;

            Rect slot = new Rect(
                column * (size + gap),
                row * (size + gap),
                size,
                size
            );

            if (inventory == null ||
                i >= inventory.Items.Count)
            {
                GUI.Box(slot, "");
                continue;
            }

            var entry = inventory.Items[i];

            if (entry == null ||
                entry.item == null ||
                entry.stackID == 0 ||
                entry.quantity <= 0)
            {
                GUI.Box(slot, "");
                continue;
            }

            string label =
                entry.item.itemName +
                "\nx" + entry.quantity;

            if (GUI.Button(slot, label, style))
            {
                ulong selectedStackID = entry.stackID;
                ItemData selectedItem = entry.item;

                if (taking)
                {
                    chest.TakeItem(
                        player,
                        selectedStackID,
                        selectedItem,
                        1
                    );
                }
                else
                {
                    chest.DepositItem(
                        player,
                        selectedStackID,
                        selectedItem,
                        1
                    );
                }

                break;
            }
        }

        GUI.EndGroup();
    }
}
