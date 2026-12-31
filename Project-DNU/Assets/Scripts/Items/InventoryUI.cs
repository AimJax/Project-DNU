using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(-110)]
public class InventoryUI : MonoBehaviour
{
    private const int Columns = 5;

    private readonly Dictionary<PlayerInput, int> opened = new();
    private readonly List<PlayerInput> closeQueue = new();

    private readonly List<(PlayerInput player, int index)>
        selectionQueue = new();

    private readonly Color panelColor =
        new Color(0.065f, 0.075f, 0.085f, 0.98f);

    private readonly Color borderColor =
        new Color(0.45f, 0.38f, 0.25f, 1f);

    private readonly Color emptySlotColor =
        new Color(0.11f, 0.12f, 0.13f, 1f);

    private readonly Color filledSlotColor =
        new Color(0.20f, 0.19f, 0.16f, 1f);

    private readonly Color selectedColor =
        new Color(0.32f, 0.26f, 0.16f, 1f);

    private readonly Color accentColor =
        new Color(0.77f, 0.65f, 0.42f, 1f);

    private GUIStyle titleStyle;
    private GUIStyle textStyle;
    private GUIStyle itemStyle;
    private GUIStyle quantityStyle;
    private GUIStyle detailTitleStyle;
    private GUIStyle detailTextStyle;
    private GUIStyle useButtonStyle;

    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        GameObject system = new GameObject("Inventory UI");

        DontDestroyOnLoad(system);

        system.AddComponent<InventoryUI>();
    }

    private void OnDisable()
    {
        opened.Clear();

        InventoryMenuFocus.CloseAll(
            InventoryMenuFocus.Menu.Inventory
        );
    }

    private void Update()
    {
        closeQueue.Clear();

        foreach (var entry in opened)
        {
            if (entry.Key == null ||
                !PlayerInteraction.CanControlPlayer(entry.Key) ||
                !InventoryMenuFocus.IsOpen(
                    entry.Key,
                    InventoryMenuFocus.Menu.Inventory))
            {
                closeQueue.Add(entry.Key);
            }
        }

        foreach (PlayerInput player in closeQueue)
            CloseInventory(player);

        foreach (PlayerInput player in PlayerInput.all)
        {
            if (!PlayerInteraction.CanControlPlayer(player))
                continue;

            if (InventoryMenuFocus.IsOpen(
                player,
                InventoryMenuFocus.Menu.Chest))
                continue;

            bool gamepadMode =
                player.currentControlScheme == "Gamepad";

            foreach (InputDevice device in player.devices)
            {
                if (!gamepadMode && device is Keyboard keyboard)
                {
                    if (keyboard.iKey.wasPressedThisFrame)
                    {
                        ToggleInventory(player);
                        break;
                    }

                    if (!opened.ContainsKey(player))
                        continue;

                    if (keyboard.escapeKey.wasPressedThisFrame)
                    {
                        CloseInventory(player);
                        break;
                    }

                    if (keyboard.leftArrowKey.wasPressedThisFrame)
                        MoveSelection(player, -1, 0);

                    else if (keyboard.rightArrowKey.wasPressedThisFrame)
                        MoveSelection(player, 1, 0);

                    else if (keyboard.upArrowKey.wasPressedThisFrame)
                        MoveSelection(player, 0, -1);

                    else if (keyboard.downArrowKey.wasPressedThisFrame)
                        MoveSelection(player, 0, 1);

                    if (keyboard.eKey.wasPressedThisFrame)
                        UseSelected(player);

                    else if (keyboard.qKey.wasPressedThisFrame)
                        DropSelected(player);
                }

                if (gamepadMode && device is Gamepad gamepad)
                {
                    if (gamepad.selectButton.wasPressedThisFrame)
                    {
                        ToggleInventory(player);
                        break;
                    }

                    if (!opened.ContainsKey(player))
                        continue;

                    if (gamepad.buttonEast.wasPressedThisFrame)
                    {
                        CloseInventory(player);
                        break;
                    }

                    bool debugCombination =
                        gamepad.leftStickButton.isPressed &&
                        gamepad.rightStickButton.isPressed;

                    if (debugCombination)
                        continue;

                    if (gamepad.dpad.left.wasPressedThisFrame)
                        MoveSelection(player, -1, 0);

                    else if (gamepad.dpad.right.wasPressedThisFrame)
                        MoveSelection(player, 1, 0);

                    else if (gamepad.dpad.up.wasPressedThisFrame)
                        MoveSelection(player, 0, -1);

                    else if (gamepad.dpad.down.wasPressedThisFrame)
                        MoveSelection(player, 0, 1);

                    // Xbox A: use item.
                    if (gamepad.buttonSouth.wasPressedThisFrame)
                        UseSelected(player);

                    // Xbox X: drop item.
                    else if (gamepad.buttonWest.wasPressedThisFrame)
                        DropSelected(player);
                }
            }
        }

        InventoryMenuFocus.RefreshCursor();
    }

    private void ToggleInventory(PlayerInput player)
    {
        if (InventoryMenuFocus.IsOpen(
            player,
            InventoryMenuFocus.Menu.Inventory))
        {
            CloseInventory(player);
            return;
        }

        if (InventoryMenuFocus.Open(
            player,
            InventoryMenuFocus.Menu.Inventory))
        {
            opened[player] = 0;
        }
    }

    private void CloseInventory(PlayerInput player)
    {
        opened.Remove(player);

        InventoryMenuFocus.Close(
            player,
            InventoryMenuFocus.Menu.Inventory
        );
    }

    private void MoveSelection(
        PlayerInput player,
        int horizontal,
        int vertical)
    {
        if (!opened.TryGetValue(player, out int selected))
            return;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
            return;

        int maxSlots = Mathf.Max(1, inventory.maxSlots);

        selected = Mathf.Clamp(
            selected, 0, maxSlots - 1
        );

        int row = selected / Columns;
        int column = selected % Columns;

        int targetRow = row + vertical;
        int targetColumn = column + horizontal;

        if (targetRow < 0 ||
            targetColumn < 0 ||
            targetColumn >= Columns)
            return;

        int targetIndex =
            targetRow * Columns + targetColumn;

        if (targetIndex < 0 ||
            targetIndex >= maxSlots)
            return;

        opened[player] = targetIndex;
    }

    private void UseSelected(PlayerInput player)
    {
        if (!opened.TryGetValue(player, out int index))
            return;

        UseSlot(player, index);
    }

    private void DropSelected(PlayerInput player)
    {
        if (!opened.TryGetValue(player, out int index))
            return;

        DropSlot(player, index);
    }

    private void UseSlot(PlayerInput player, int index)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return;

        if (!InventoryMenuFocus.IsOpen(
            player,
            InventoryMenuFocus.Menu.Inventory))
            return;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        PlayerItemUse itemUse =
            player.GetComponent<PlayerItemUse>();

        if (inventory == null || itemUse == null)
            return;

        if (index < 0 || index >= inventory.Items.Count)
            return;

        var entry = inventory.Items[index];

        if (entry == null ||
            entry.item == null ||
            entry.stackID == 0 ||
            entry.quantity <= 0 ||
            entry.item.useEffect == ItemUseEffect.None)
            return;

        itemUse.RequestUse(entry.stackID);
    }

    private void DropSlot(PlayerInput player, int index)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return;

        if (!InventoryMenuFocus.IsOpen(
            player,
            InventoryMenuFocus.Menu.Inventory))
            return;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        PlayerItemDrop itemDrop =
            player.GetComponent<PlayerItemDrop>();

        if (inventory == null || itemDrop == null)
            return;

        if (index < 0 || index >= inventory.Items.Count)
            return;

        var entry = inventory.Items[index];

        if (entry == null ||
            entry.item == null ||
            entry.stackID == 0 ||
            entry.quantity <= 0 ||
            entry.item.worldPrefab == null)
            return;

        itemDrop.RequestDrop(entry.stackID);
    }

    private bool CanUseMouse(PlayerInput player)
    {
        if (player.currentControlScheme != "KeyboardMouse")
            return false;

        foreach (InputDevice device in player.devices)
        {
            if (device is Mouse)
                return true;
        }

        return false;
    }

    private void InitializeStyles()
    {
        if (titleStyle != null)
            return;

        titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 23,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };

        titleStyle.normal.textColor = accentColor;

        textStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter
        };

        textStyle.normal.textColor =
            new Color(0.82f, 0.82f, 0.78f);

        itemStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true,
            clipping = TextClipping.Clip
        };

        itemStyle.normal.textColor = Color.white;

        quantityStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleRight
        };

        quantityStyle.normal.textColor = accentColor;

        detailTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 17,
            fontStyle = FontStyle.Bold,
            clipping = TextClipping.Clip
        };

        detailTitleStyle.normal.textColor = accentColor;

        detailTextStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            wordWrap = true,
            clipping = TextClipping.Clip
        };

        detailTextStyle.normal.textColor =
            new Color(0.87f, 0.87f, 0.84f);

        useButtonStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold
        };

        useButtonStyle.normal.textColor = accentColor;
    }

    private void OnGUI()
    {
        InitializeStyles();

        selectionQueue.Clear();

        foreach (var entry in opened)
        {
            PlayerInput player = entry.Key;

            if (player == null)
                continue;

            if (!InventoryMenuFocus.IsOpen(
                player,
                InventoryMenuFocus.Menu.Inventory))
                continue;

            int selected = DrawInventory(
                player, entry.Value
            );

            if (selected != entry.Value)
                selectionQueue.Add((player, selected));
        }

        foreach (var selection in selectionQueue)
        {
            if (opened.ContainsKey(selection.player))
                opened[selection.player] = selection.index;
        }
    }

    private void DrawRectangle(Rect rect, Color color)
    {
        Color previousColor = GUI.color;

        GUI.color = color;

        GUI.DrawTexture(
            rect,
            Texture2D.whiteTexture
        );

        GUI.color = previousColor;
    }

    private int DrawInventory(
        PlayerInput player,
        int selected)
    {
        Camera cam = player.camera;

        if (cam == null || !cam.enabled)
            return selected;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
            return selected;

        int maxSlots = Mathf.Max(1, inventory.maxSlots);
        int usedSlots = inventory.Items.Count;

        selected = Mathf.Clamp(
            selected, 0, maxSlots - 1
        );

        Rect viewport = cam.pixelRect;

        float width = Mathf.Min(
            700f, viewport.width * 0.92f
        );

        float height = Mathf.Min(
            560f, viewport.height * 0.92f
        );

        if (width < 180f || height < 180f)
            return selected;

        bool compact =
            width < 400f || height < 400f;

        float padding = compact ? 8f : 20f;
        float gap = compact ? 3f : 6f;
        float header = compact ? 50f : 80f;
        float footer = compact ? 24f : 36f;
        float detailHeight = compact ? 67f : 105f;

        float x = viewport.x +
            (viewport.width - width) / 2f;

        float y = Screen.height -
            viewport.yMax +
            (viewport.height - height) / 2f;

        bool mouseAllowed = CanUseMouse(player);

        GUI.BeginGroup(
            new Rect(x, y, width, height)
        );

        DrawRectangle(
            new Rect(0, 0, width, height),
            borderColor
        );

        DrawRectangle(
            new Rect(2, 2, width - 4, height - 4),
            panelColor
        );

        titleStyle.fontSize = compact ? 16 : 23;
        textStyle.fontSize = compact ? 10 : 13;

        GUI.Label(
            new Rect(0, 4, width, compact ? 22 : 35),
            "INVENTORY",
            titleStyle
        );

        GUI.Label(
            new Rect(0, compact ? 25 : 39, width, 20),
            $"{usedSlots} / {maxSlots} Slots",
            textStyle
        );

        float barWidth = width - padding * 2f;
        float barY = compact ? 44f : 67f;

        DrawRectangle(
            new Rect(padding, barY, barWidth, 4),
            emptySlotColor
        );

        DrawRectangle(
            new Rect(
                padding,
                barY,
                barWidth * Mathf.Clamp01(
                    (float)usedSlots / maxSlots),
                4),
            accentColor
        );

        int rows = Mathf.Max(
            1,
            Mathf.CeilToInt(maxSlots / (float)Columns)
        );

        float gridHeight =
            height - header - footer -
            detailHeight - gap * 2f;

        float slotWidth = Mathf.Min(
            (width - padding * 2 -
                gap * (Columns - 1)) / Columns,

            ((gridHeight - gap * (rows - 1))
                / rows) * 1.25f
        );

        float slotHeight = slotWidth / 1.25f;

        if (slotWidth > 4f && slotHeight > 4f)
        {
            float gridWidth =
                Columns * slotWidth +
                gap * (Columns - 1);

            float startX =
                (width - gridWidth) / 2f;

            float actualGridHeight =
                rows * slotHeight +
                gap * (rows - 1);

            float startY =
                header +
                (gridHeight - actualGridHeight) / 2f;

            for (int i = 0; i < maxSlots; i++)
            {
                int column = i % Columns;
                int row = i / Columns;

                Rect slot = new Rect(
                    startX + column * (slotWidth + gap),
                    startY + row * (slotHeight + gap),
                    slotWidth,
                    slotHeight
                );

                Event currentEvent = Event.current;

                if (mouseAllowed &&
                    currentEvent.type == EventType.MouseDown &&
                    currentEvent.button == 0 &&
                    slot.Contains(currentEvent.mousePosition))
                {
                    selected = i;
                    currentEvent.Use();
                }

                DrawSlot(
                    slot,
                    inventory,
                    i,
                    i == selected
                );
            }
        }

        DrawItemDetails(
            new Rect(
                padding,
                height - footer - detailHeight,
                width - padding * 2,
                detailHeight),
            player,
            inventory,
            selected,
            compact
        );

        bool gamepadMode =
            player.currentControlScheme == "Gamepad";

        string controls = gamepadMode
            ? "[D-pad] Navigate  [A] Use  [X] Drop  [B / View] Close"
            : "[Left Click] Select  [E] Use  [Q] Drop  [I / Esc] Close";

        if (compact)
        {
            controls = gamepadMode
                ? "D-pad: Select | A: Use | X: Drop | B: Close"
                : "Click: Select | E: Use | Q: Drop | I: Close";
        }

        GUI.Label(
            new Rect(0, height - footer, width, footer),
            controls,
            textStyle
        );

        GUI.EndGroup();

        return selected;
    }

    private void DrawSlot(
        Rect slot,
        PlayerInventory inventory,
        int index,
        bool selected)
    {
        bool occupied =
            index < inventory.Items.Count &&
            inventory.Items[index] != null &&
            inventory.Items[index].item != null &&
            inventory.Items[index].quantity > 0;

        float border = selected ? 2f : 1f;

        DrawRectangle(
            slot,
            selected ? accentColor : borderColor
        );

        Rect inner = new Rect(
            slot.x + border,
            slot.y + border,
            slot.width - border * 2,
            slot.height - border * 2
        );

        Color background = selected
            ? selectedColor
            : occupied
                ? filledSlotColor
                : emptySlotColor;

        DrawRectangle(inner, background);

        if (!occupied)
            return;

        var entry = inventory.Items[index];

        float quantityHeight = Mathf.Min(
            19f,
            slot.height * 0.28f
        );

        itemStyle.fontSize = Mathf.Clamp(
            Mathf.RoundToInt(slot.width * 0.14f),
            8, 13
        );

        quantityStyle.fontSize = itemStyle.fontSize;

        Rect content = new Rect(
            slot.x + 4,
            slot.y + 3,
            slot.width - 8,
            slot.height - quantityHeight - 5
        );

        Rect iconArea = new Rect(
            slot.center.x - content.width / 2f,
            slot.center.y - content.height / 2f,
            content.width,
            content.height
        );

        if (content.width > 0 &&
            content.height > 0)
        {
            if (!DrawIcon(iconArea, entry.item.icon))
            {
                GUI.Label(
                    content,
                    entry.item.itemName,
                    itemStyle
                );
            }
        }

        GUI.Label(
            new Rect(
                slot.x + 2,
                slot.yMax - quantityHeight,
                slot.width - 6,
                quantityHeight),
            $"x{entry.quantity}",
            quantityStyle
        );
    }

    private void DrawItemDetails(
        Rect area,
        PlayerInput player,
        PlayerInventory inventory,
        int index,
        bool compact)
    {
        DrawRectangle(area, borderColor);

        DrawRectangle(
            new Rect(
                area.x + 1,
                area.y + 1,
                area.width - 2,
                area.height - 2),
            emptySlotColor
        );

        detailTitleStyle.fontSize =
            compact ? 12 : 17;

        detailTextStyle.fontSize =
            compact ? 9 : 13;

        useButtonStyle.fontSize =
            compact ? 9 : 12;

        float top = compact ? 18f : 25f;
        float infoHeight = compact ? 16f : 22f;
        float pad = compact ? 5f : 10f;

        bool occupied =
            index < inventory.Items.Count &&
            inventory.Items[index] != null &&
            inventory.Items[index].item != null &&
            inventory.Items[index].quantity > 0;

        if (!occupied)
        {
            GUI.Label(
                new Rect(
                    area.x + pad,
                    area.y + pad,
                    area.width - pad * 2,
                    top),
                "Empty Slot",
                detailTitleStyle
            );

            return;
        }

        var entry = inventory.Items[index];

        bool usable =
            entry.item.useEffect != ItemUseEffect.None;

        bool droppable =
            entry.item.worldPrefab != null &&
            player.GetComponent<PlayerItemDrop>() != null;

        bool gamepadMode =
            player.currentControlScheme == "Gamepad";

        float buttonWidth = Mathf.Min(
            compact ? 55f : 85f,
            (area.width - pad * 2f) * 0.25f
        );

        float buttonGap = 5f;

        int buttonCount =
            (usable ? 1 : 0) +
            (droppable ? 1 : 0);

        float titleWidth =
            area.width - pad * 2 -
            buttonCount * (buttonWidth + buttonGap);

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + 3,
                Mathf.Max(1f, titleWidth),
                top),
            entry.item.itemName,
            detailTitleStyle
        );

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + top,
                area.width - pad * 2,
                infoHeight),
            $"Quantity: {entry.quantity}   |   " +
            $"Base Value: {entry.item.baseValue}",
            detailTextStyle
        );

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + top + infoHeight,
                area.width - pad * 2,
                area.height - top - infoHeight - 4),
            entry.item.description,
            detailTextStyle
        );

        float buttonX = area.xMax - pad;

        // DROP button on the right.

        if (droppable)
        {
            buttonX -= buttonWidth;

            Rect dropButton = new Rect(
                buttonX,
                area.y + 3,
                buttonWidth,
                top - 2f
            );

            string dropLabel =
                gamepadMode ? "[X] DROP" : "DROP";

            if (DrawActionButton(
                dropButton,
                dropLabel,
                player))
            {
                DropSlot(player, index);
                return;
            }

            buttonX -= buttonGap;
        }

        // USE button next to DROP.

        if (usable)
        {
            buttonX -= buttonWidth;

            Rect useButton = new Rect(
                buttonX,
                area.y + 3,
                buttonWidth,
                top - 2f
            );

            string useLabel =
                gamepadMode ? "[A] USE" : "USE";

            if (DrawActionButton(
                useButton,
                useLabel,
                player))
            {
                UseSlot(player, index);
            }
        }
    }

    private bool DrawActionButton(
        Rect button,
        string label,
        PlayerInput player)
    {
        DrawRectangle(button, accentColor);

        DrawRectangle(
            new Rect(
                button.x + 1,
                button.y + 1,
                button.width - 2,
                button.height - 2),
            selectedColor
        );

        GUI.Label(
            button,
            label,
            useButtonStyle
        );

        Event currentEvent = Event.current;

        if (CanUseMouse(player) &&
            currentEvent.type == EventType.MouseDown &&
            currentEvent.button == 0 &&
            button.Contains(currentEvent.mousePosition))
        {
            currentEvent.Use();

            return true;
        }

        return false;
    }

    private bool DrawIcon(Rect area, Sprite sprite)
    {
        if (sprite == null ||
            sprite.texture == null)
            return false;

        if (sprite.packed &&
            (sprite.packingMode == SpritePackingMode.Tight ||
             sprite.packingRotation != SpritePackingRotation.None))
            return false;

        Rect source = sprite.textureRect;

        if (source.width <= 0 ||
            source.height <= 0)
            return false;

        Texture2D texture = sprite.texture;

        Rect uv = new Rect(
            source.x / texture.width,
            source.y / texture.height,
            source.width / texture.width,
            source.height / texture.height
        );

        float scale = Mathf.Min(
            area.width / source.width,
            area.height / source.height
        );

        float width = source.width * scale;
        float height = source.height * scale;

        Rect destination = new Rect(
            area.x + (area.width - width) / 2f,
            area.y + (area.height - height) / 2f,
            width,
            height
        );

        GUI.DrawTextureWithTexCoords(
            destination,
            texture,
            uv
        );

        return true;
    }
}