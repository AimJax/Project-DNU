
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public class InventoryUI : MonoBehaviour
{
    private readonly HashSet<PlayerInput> opened = new();

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        GameObject system = new GameObject("Inventory UI");

        DontDestroyOnLoad(system);

        system.AddComponent<InventoryUI>();
    }

    private void Update()
    {
        opened.RemoveWhere(player =>
            player == null ||
            !PlayerInteraction.CanControlPlayer(player));

        foreach (PlayerInput player in PlayerInput.all)
        {
            if (!PlayerInteraction.CanControlPlayer(player))
                continue;

            foreach (InputDevice device in player.devices)
            {
                if (device is Keyboard keyboard &&
                    keyboard.iKey.wasPressedThisFrame)
                {
                    ToggleInventory(player);
                    break;
                }

                if (device is Gamepad gamepad &&
                    gamepad.selectButton.wasPressedThisFrame)
                {
                    ToggleInventory(player);
                    break;
                }
            }
        }
    }

    private void ToggleInventory(PlayerInput player)
    {
        if (!opened.Remove(player))
            opened.Add(player);
    }

    private void OnGUI()
    {
        foreach (PlayerInput player in opened)
        {
            if (player == null)
                continue;

            DrawInventory(player);
        }
    }

    private void DrawInventory(PlayerInput player)
    {
        Camera cam = player.camera;

        if (cam == null || !cam.enabled)
            return;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        int maxSlots = inventory != null
            ? inventory.maxSlots : 20;

        int usedSlots = inventory != null
            ? inventory.Items.Count : 0;

        Rect viewport = cam.pixelRect;

        float width = Mathf.Min(
            500f, viewport.width * 0.9f);

        float height = Mathf.Min(
            420f, viewport.height * 0.9f);

        float x = viewport.x +
            (viewport.width - width) / 2f;

        float y = Screen.height -
            viewport.yMax +
            (viewport.height - height) / 2f;

        GUI.BeginGroup(new Rect(x, y, width, height));

        GUI.Box(
            new Rect(0, 0, width, height), "");

        GUIStyle title = new GUIStyle(GUI.skin.label);
        title.fontSize = 22;
        title.fontStyle = FontStyle.Bold;
        title.alignment = TextAnchor.MiddleCenter;

        GUI.Label(
            new Rect(0, 8, width, 35),
            "INVENTORY", title);

        GUIStyle centered = new GUIStyle(GUI.skin.label);
        centered.alignment = TextAnchor.MiddleCenter;
        centered.wordWrap = true;

        GUI.Label(
            new Rect(0, 43, width, 25),
            $"{usedSlots} / {maxSlots} Slots",
            centered);

        int columns = 5;
        int rows = Mathf.Max(
            1, Mathf.CeilToInt(maxSlots / 5f));

        float gap = 5f;
        float slotSize = Mathf.Min(
            (width - 40f - gap * 4f) / columns,
            (height - 110f - gap * (rows - 1)) / rows
        );

        if (slotSize > 0f)
        {
            float gridWidth =
                columns * slotSize + gap * 4f;

            float startX = (width - gridWidth) / 2f;

            for (int i = 0; i < maxSlots; i++)
            {
                int column = i % columns;
                int row = i / columns;

                Rect slot = new Rect(
                    startX + column * (slotSize + gap),
                    75f + row * (slotSize + gap),
                    slotSize,
                    slotSize
                );

                GUI.Box(slot, "");

                if (inventory == null ||
                    i >= inventory.Items.Count)
                    continue;

                var entry = inventory.Items[i];

                if (entry.item == null)
                    continue;

                if (entry.item.icon != null)
                {
                    Sprite icon = entry.item.icon;

                    GUI.DrawTexture(
                        new Rect(
                            slot.x + 5,
                            slot.y + 5,
                            slot.width - 10,
                            slot.height - 25
                        ),
                        icon.texture,
                        ScaleMode.ScaleToFit
                    );
                }
                else
                {
                    GUI.Label(
                        new Rect(
                            slot.x + 2,
                            slot.y + 2,
                            slot.width - 4,
                            slot.height - 22
                        ),
                        entry.item.itemName,
                        centered
                    );
                }

                GUI.Label(
                    new Rect(
                        slot.x,
                        slot.yMax - 22,
                        slot.width,
                        20
                    ),
                    $"x{entry.quantity}",
                    centered
                );
            }
        }

        string closeButton =
            player.currentControlScheme == "Gamepad"
                ? "[Select] Close Inventory"
                : "[I] Close Inventory";

        GUI.Label(
            new Rect(0, height - 30, width, 25),
            closeButton,
            centered
        );

        GUI.EndGroup();
    }
}
