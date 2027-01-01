using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(-110)]
public class InventoryUI : MonoBehaviour
{
    private const int Columns = 5;
    private const float RepeatDelay = 0.35f;
    private const float RepeatInterval = 0.08f;

    private sealed class QuantitySelection
    {
        public ulong stackID;
        public ItemData item;
        public int amount = 1;
        public int maximum = 1;
        public int repeatDirection;
        public float nextRepeatTime;
        public bool dragging;
    }

    private readonly Dictionary<PlayerInput, int> opened = new();
    private readonly Dictionary<PlayerInput, QuantitySelection> quantities = new();
    private readonly List<PlayerInput> closeQueue = new();
    private readonly List<(PlayerInput player, int index)> selectionQueue = new();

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

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        GameObject system = new GameObject("Inventory UI");
        DontDestroyOnLoad(system);
        system.AddComponent<InventoryUI>();
    }

    private void OnDisable()
    {
        opened.Clear();
        quantities.Clear();

        InventoryMenuFocus.CloseAll(
            InventoryMenuFocus.Menu.Inventory);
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

            if (quantities.TryGetValue(
                player, out QuantitySelection selection))
            {
                if (!RefreshQuantity(player, selection))
                {
                    quantities.Remove(player);
                    continue;
                }

                HandleQuantityInput(player, selection);
                continue;
            }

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
                    {
                        DropSelected(player);
                        break;
                    }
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

                    if (gamepad.buttonSouth.wasPressedThisFrame)
                        UseSelected(player);

                    else if (gamepad.buttonWest.wasPressedThisFrame)
                    {
                        DropSelected(player);
                        break;
                    }
                }
            }
        }

        InventoryMenuFocus.RefreshCursor();
    }

    private void ToggleInventory(PlayerInput player)
    {
        if (InventoryMenuFocus.IsOpen(
            player, InventoryMenuFocus.Menu.Inventory))
        {
            CloseInventory(player);
            return;
        }

        if (InventoryMenuFocus.Open(
            player, InventoryMenuFocus.Menu.Inventory))
        {
            opened[player] = 0;
        }
    }

    private void CloseInventory(PlayerInput player)
    {
        quantities.Remove(player);
        opened.Remove(player);

        InventoryMenuFocus.Close(
            player, InventoryMenuFocus.Menu.Inventory);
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

        bool hasEquipment =
            player.GetComponent<PlayerEquipment>() != null;

        selected = Mathf.Clamp(
            selected, 0,
            maxSlots + (hasEquipment ? 1 : -1));

        int rows =
            Mathf.CeilToInt(maxSlots / (float)Columns);

        if (hasEquipment && selected >= maxSlots)
        {
            if (vertical != 0)
            {
                opened[player] = maxSlots +
                    Mathf.Clamp(
                        selected - maxSlots + vertical,
                        0, 1);
            }
            else if (horizontal < 0)
            {
                int target =
                    selected == maxSlots ? 0 : rows - 1;

                opened[player] = Mathf.Min(
                    maxSlots - 1,
                    target * Columns + Columns - 1);
            }

            return;
        }

        if (hasEquipment &&
            horizontal > 0 &&
            (selected % Columns == Columns - 1 ||
             selected == maxSlots - 1))
        {
            opened[player] = maxSlots +
                (selected / Columns < (rows + 1) / 2 ? 0 : 1);

            return;
        }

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

        if (targetIndex < 0 || targetIndex >= maxSlots)
            return;

        opened[player] = targetIndex;
    }

    private void UseSelected(PlayerInput player)
    {
        if (opened.TryGetValue(player, out int index))
            UseSlot(player, index);
    }

    private void DropSelected(PlayerInput player)
    {
        if (opened.TryGetValue(player, out int index))
            DropSlot(player, index);
    }

    private bool CanAccessInventory(PlayerInput player)
    {
        return player != null &&
            PlayerInteraction.CanControlPlayer(player) &&
            InventoryMenuFocus.IsOpen(
                player,
                InventoryMenuFocus.Menu.Inventory);
    }

    private void UseSlot(PlayerInput player, int index)
    {
        if (!CanAccessInventory(player) ||
            quantities.ContainsKey(player))
            return;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        PlayerItemUse itemUse =
            player.GetComponent<PlayerItemUse>();

        if (inventory == null)
            return;

        PlayerEquipment equipment =
            player.GetComponent<PlayerEquipment>();

        int maxSlots = Mathf.Max(1, inventory.maxSlots);

        if (equipment != null && index >= maxSlots)
        {
            int slotIndex = index - maxSlots;

            if (slotIndex == 1 && equipment.IsOffHandLocked())
                return;

            if (slotIndex == 0 || slotIndex == 1)
            {
                equipment.RequestUnequip(
                    slotIndex == 0
                        ? EquipmentSlot.MainHand
                        : EquipmentSlot.OffHand);
            }

            return;
        }

        if (index < 0 || index >= inventory.Items.Count)
            return;

        var entry = inventory.Items[index];

        if (entry == null ||
            entry.item == null ||
            entry.stackID == 0 ||
            entry.quantity <= 0)
            return;

        if (entry.item.category == ItemCategory.Equipment)
        {
            if (equipment != null)
                equipment.RequestEquip(entry.stackID);

            return;
        }

        if (itemUse != null &&
            entry.item.useEffect != ItemUseEffect.None)
        {
            itemUse.RequestUse(entry.stackID);
        }
    }

    private void DropSlot(PlayerInput player, int index)
    {
        if (!CanAccessInventory(player) ||
            quantities.ContainsKey(player))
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

        if (entry.quantity == 1)
        {
            itemDrop.RequestDrop(entry.stackID, 1);
            return;
        }

        quantities[player] = new QuantitySelection
        {
            stackID = entry.stackID,
            item = entry.item,
            amount = 1,
            maximum = entry.quantity
        };
    }

    private bool RefreshQuantity(
        PlayerInput player,
        QuantitySelection selection)
    {
        if (!CanAccessInventory(player))
            return false;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
            return false;

        foreach (var entry in inventory.Items)
        {
            if (entry == null ||
                entry.stackID != selection.stackID ||
                entry.item != selection.item ||
                entry.quantity <= 0 ||
                entry.item == null ||
                entry.item.worldPrefab == null)
                continue;

            selection.maximum = entry.quantity;

            selection.amount = Mathf.Clamp(
                selection.amount, 1, selection.maximum);

            return true;
        }

        return false;
    }

    private void ConfirmQuantity(PlayerInput player)
    {
        if (!quantities.TryGetValue(
            player, out QuantitySelection selection))
            return;

        if (!RefreshQuantity(player, selection))
        {
            quantities.Remove(player);
            return;
        }

        PlayerItemDrop itemDrop =
            player.GetComponent<PlayerItemDrop>();

        quantities.Remove(player);

        if (itemDrop != null)
        {
            itemDrop.RequestDrop(
                selection.stackID, selection.amount);
        }
    }

    private void ChangeQuantity(
        QuantitySelection selection,
        int direction)
    {
        selection.amount = Mathf.Clamp(
            selection.amount + direction,
            1, selection.maximum);
    }

    private void HandleQuantityRepeat(
        QuantitySelection selection,
        int direction)
    {
        if (direction == 0)
        {
            selection.repeatDirection = 0;
            return;
        }

        float now = Time.unscaledTime;

        if (selection.repeatDirection != direction)
        {
            selection.repeatDirection = direction;
            ChangeQuantity(selection, direction);
            selection.nextRepeatTime = now + RepeatDelay;
            return;
        }

        if (now >= selection.nextRepeatTime)
        {
            ChangeQuantity(selection, direction);
            selection.nextRepeatTime = now + RepeatInterval;
        }
    }

    private void HandleQuantityInput(
        PlayerInput player,
        QuantitySelection selection)
    {
        bool gamepadMode =
            player.currentControlScheme == "Gamepad";

        int direction = 0;

        foreach (InputDevice device in player.devices)
        {
            if (!gamepadMode && device is Mouse mouse)
            {
                float scroll = mouse.scroll.ReadValue().y;

                if (scroll > 0f)
                    ChangeQuantity(selection, 1);

                else if (scroll < 0f)
                    ChangeQuantity(selection, -1);

                if (!mouse.leftButton.isPressed)
                    selection.dragging = false;
            }

            if (!gamepadMode && device is Keyboard keyboard)
            {
                if (keyboard.escapeKey.wasPressedThisFrame ||
                    keyboard.iKey.wasPressedThisFrame)
                {
                    quantities.Remove(player);
                    return;
                }

                bool decrease =
                    keyboard.aKey.isPressed ||
                    keyboard.leftArrowKey.isPressed;

                bool increase =
                    keyboard.dKey.isPressed ||
                    keyboard.rightArrowKey.isPressed;

                direction =
                    (increase ? 1 : 0) -
                    (decrease ? 1 : 0);

                if (keyboard.enterKey.wasPressedThisFrame ||
                    keyboard.eKey.wasPressedThisFrame)
                {
                    ConfirmQuantity(player);
                    return;
                }
            }

            if (gamepadMode && device is Gamepad gamepad)
            {
                if (gamepad.buttonEast.wasPressedThisFrame ||
                    gamepad.selectButton.wasPressedThisFrame)
                {
                    quantities.Remove(player);
                    return;
                }

                bool decrease = gamepad.dpad.left.isPressed;
                bool increase = gamepad.dpad.right.isPressed;

                direction =
                    (increase ? 1 : 0) -
                    (decrease ? 1 : 0);

                if (gamepad.dpad.down.wasPressedThisFrame)
                    selection.amount = 1;

                if (gamepad.dpad.up.wasPressedThisFrame)
                    selection.amount = selection.maximum;

                if (gamepad.buttonSouth.wasPressedThisFrame)
                {
                    ConfirmQuantity(player);
                    return;
                }
            }
        }

        HandleQuantityRepeat(selection, direction);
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

            int selected =
                DrawInventory(player, entry.Value);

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
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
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

        PlayerEquipment equipment =
            player.GetComponent<PlayerEquipment>();

        selected = Mathf.Clamp(
            selected, 0,
            maxSlots + (equipment != null ? 1 : -1));

        Rect viewport = cam.pixelRect;

        float width =
            Mathf.Min(700f, viewport.width * 0.92f);

        float height =
            Mathf.Min(560f, viewport.height * 0.92f);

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

        bool mouseAllowed =
            CanUseMouse(player) &&
            !quantities.ContainsKey(player);

        GUI.BeginGroup(new Rect(x, y, width, height));

        DrawRectangle(
            new Rect(0, 0, width, height),
            borderColor);

        DrawRectangle(
            new Rect(2, 2, width - 4, height - 4),
            panelColor);

        titleStyle.fontSize = compact ? 16 : 23;
        textStyle.fontSize = compact ? 10 : 13;

        GUI.Label(
            new Rect(0, 4, width, compact ? 22 : 35),
            "INVENTORY", titleStyle);

        // TOTAL CARRY WEIGHT
        PlayerCarryWeight carryWeight =
            player.GetComponent<PlayerCarryWeight>();

        string inventorySummary =
            $"{usedSlots} / {maxSlots} Slots";

        if (carryWeight != null &&
            carryWeight.TryGetWeights(
                out float bagWeight,
                out float equippedWeight))
        {
            float total = bagWeight + equippedWeight;

            inventorySummary += compact
                ? $"  |  Wt: {total:0.##}"
                : $"  |  Total Weight: {total:0.##}";
        }

        GUI.Label(
            new Rect(0, compact ? 25 : 39, width, 20),
            inventorySummary,
            textStyle);

        float barWidth = width - padding * 2f;
        float barY = compact ? 44f : 67f;

        DrawRectangle(
            new Rect(padding, barY, barWidth, 4),
            emptySlotColor);

        DrawRectangle(
            new Rect(
                padding, barY,
                barWidth * Mathf.Clamp01(
                    (float)usedSlots / maxSlots),
                4),
            accentColor);

        int rows = Mathf.Max(
            1,
            Mathf.CeilToInt(maxSlots / (float)Columns));

        float gridHeight =
            height - header - footer -
            detailHeight - gap * 2f;

        float equipmentWidth = equipment != null
            ? Mathf.Min(
                compact ? 100f : 150f,
                (width - padding * 2f) * 0.30f)
            : 0f;

        float equipmentGap =
            equipment != null ? gap * 2f : 0f;

        float bagAreaWidth =
            width - padding * 2f -
            equipmentWidth - equipmentGap;

        float slotWidth = Mathf.Min(
            (bagAreaWidth - gap * (Columns - 1)) / Columns,
            ((gridHeight - gap * (rows - 1)) / rows) * 1.25f);

        float slotHeight = slotWidth / 1.25f;

        if (slotWidth > 4f && slotHeight > 4f)
        {
            float gridWidth =
                Columns * slotWidth + gap * (Columns - 1);

            float startX =
                padding + (bagAreaWidth - gridWidth) / 2f;

            float actualGridHeight =
                rows * slotHeight + gap * (rows - 1);

            float startY =
                header + (gridHeight - actualGridHeight) / 2f;

            for (int i = 0; i < maxSlots; i++)
            {
                int column = i % Columns;
                int row = i / Columns;

                Rect slot = new Rect(
                    startX + column * (slotWidth + gap),
                    startY + row * (slotHeight + gap),
                    slotWidth, slotHeight);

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
                    slot, inventory, i, i == selected);
            }
        }

        if (equipment != null)
        {
            float labelHeight = compact ? 13f : 18f;

            float cardHeight =
                (gridHeight - labelHeight - gap * 2f) / 2f;

            float panelX =
                width - padding - equipmentWidth;

            GUI.Label(
                new Rect(
                    panelX, header,
                    equipmentWidth, labelHeight),
                "EQUIPMENT", textStyle);

            for (int i = 0; i < 2; i++)
            {
                EquipmentSlot equipSlot =
                    i == 0
                        ? EquipmentSlot.MainHand
                        : EquipmentSlot.OffHand;

                Rect card = new Rect(
                    panelX,
                    header + labelHeight + gap +
                        i * (cardHeight + gap),
                    equipmentWidth, cardHeight);

                if (cardHeight > 4f)
                {
                    Event currentEvent = Event.current;

                    if (mouseAllowed &&
                        currentEvent.type == EventType.MouseDown &&
                        currentEvent.button == 0 &&
                        card.Contains(currentEvent.mousePosition))
                    {
                        selected = maxSlots + i;
                        currentEvent.Use();
                    }

                    DrawEquipmentSlot(
                        card,
                        equipSlot,
                        equipment.GetEquippedItem(equipSlot),
                        equipSlot == EquipmentSlot.OffHand &&
                            equipment.IsOffHandLocked(),
                        selected == maxSlots + i,
                        compact);
                }
            }
        }

        Rect details = new Rect(
            padding,
            height - footer - detailHeight,
            width - padding * 2,
            detailHeight);

        if (equipment != null && selected >= maxSlots)
        {
            EquipmentSlot equipSlot =
                selected == maxSlots
                    ? EquipmentSlot.MainHand
                    : EquipmentSlot.OffHand;

            DrawEquipmentDetails(
                details, player, equipment,
                equipSlot, selected, compact);
        }
        else
        {
            DrawItemDetails(
                details, player, inventory,
                selected, compact);
        }

        bool gamepadMode =
            player.currentControlScheme == "Gamepad";

        string controls = gamepadMode
            ? "[D-pad] Navigate  [A] Use/Equip  [X] Drop  [B / View] Close"
            : "[Left Click] Select  [E] Use/Equip  [Q] Drop  [I / Esc] Close";

        if (compact)
        {
            controls = gamepadMode
                ? "D-pad: Select | A: Action | X: Drop | B: Close"
                : "Click: Select | E: Action | Q: Drop | I: Close";
        }

        GUI.Label(
            new Rect(0, height - footer, width, footer),
            controls, textStyle);

        if (quantities.TryGetValue(
            player, out QuantitySelection selection))
        {
            DrawQuantityPopup(
                player, selection, width, height);
        }

        GUI.EndGroup();

        return selected;
    }

    private void DrawQuantityPopup(
        PlayerInput player,
        QuantitySelection selection,
        float parentWidth,
        float parentHeight)
    {
        DrawRectangle(
            new Rect(0, 0, parentWidth, parentHeight),
            new Color(0f, 0f, 0f, 0.72f));

        float width =
            Mathf.Min(360f, parentWidth - 12f);

        float height =
            Mathf.Min(230f, parentHeight - 12f);

        bool compact =
            height < 215f || width < 280f;

        float scale = height / 230f;
        float padding = compact ? 8f : 15f;

        GUI.BeginGroup(
            new Rect(
                (parentWidth - width) / 2f,
                (parentHeight - height) / 2f,
                width, height));

        DrawRectangle(
            new Rect(0, 0, width, height),
            accentColor);

        DrawRectangle(
            new Rect(2, 2, width - 4, height - 4),
            panelColor);

        titleStyle.fontSize = compact ? 16 : 21;
        textStyle.fontSize = compact ? 10 : 13;
        useButtonStyle.fontSize = compact ? 10 : 12;

        GUI.Label(
            new Rect(0, 5 * scale, width, 30 * scale),
            "DROP ITEM", titleStyle);

        GUI.Label(
            new Rect(0, 35 * scale, width, 20 * scale),
            selection.item.itemName, textStyle);

        GUI.Label(
            new Rect(0, 55 * scale, width, 20 * scale),
            $"Available: {selection.maximum}", textStyle);

        float buttonSize = compact ? 28f : 38f;
        float buttonY = 80 * scale;
        float buttonHeight = 30 * scale;

        bool mouseAllowed = CanUseMouse(player);

        if (DrawButton(
            new Rect(
                padding, buttonY,
                buttonSize, buttonHeight),
            "-", mouseAllowed))
        {
            ChangeQuantity(selection, -1);
        }

        if (DrawButton(
            new Rect(
                width - padding - buttonSize,
                buttonY, buttonSize, buttonHeight),
            "+", mouseAllowed))
        {
            ChangeQuantity(selection, 1);
        }

        GUI.Label(
            new Rect(
                padding + buttonSize,
                buttonY,
                width - 2 * (padding + buttonSize),
                buttonHeight),
            $"{selection.amount} / {selection.maximum}",
            titleStyle);

        Rect slider = new Rect(
            padding, 120 * scale,
            width - padding * 2, 9 * scale);

        DrawQuantitySlider(
            slider, selection, mouseAllowed);

        if (DrawButton(
            new Rect(
                padding, 140 * scale,
                width - padding * 2, 24 * scale),
            "MAX", mouseAllowed))
        {
            selection.amount = selection.maximum;
        }

        float actionWidth =
            (width - padding * 2 - 6) / 2f;

        float actionY = 175 * scale;

        bool cancel = DrawButton(
            new Rect(
                padding, actionY,
                actionWidth, 28 * scale),
            "CANCEL", mouseAllowed);

        bool confirm = DrawButton(
            new Rect(
                padding + actionWidth + 6,
                actionY, actionWidth, 28 * scale),
            $"DROP x{selection.amount}",
            mouseAllowed);

        bool gamepadMode =
            player.currentControlScheme == "Gamepad";

        string controls = gamepadMode
            ? "D-pad | A: Confirm | B: Cancel"
            : "Scroll / Drag | E: Confirm | Esc: Cancel";

        if (compact)
        {
            controls = gamepadMode
                ? "D-pad | A: OK | B: Back"
                : "Scroll | E: OK | Esc: Back";
        }

        GUI.Label(
            new Rect(0, 205 * scale, width, 20 * scale),
            controls, textStyle);

        GUI.EndGroup();

        if (cancel)
            quantities.Remove(player);

        else if (confirm)
            ConfirmQuantity(player);
    }

    private void DrawQuantitySlider(
        Rect slider,
        QuantitySelection selection,
        bool mouseAllowed)
    {
        Event current = Event.current;

        Rect hitArea = new Rect(
            slider.x, slider.y - 7f,
            slider.width, slider.height + 14f);

        if (mouseAllowed)
        {
            if (current.type == EventType.MouseDown &&
                current.button == 0 &&
                hitArea.Contains(current.mousePosition))
            {
                selection.dragging = true;

                SetSliderQuantity(
                    slider, selection,
                    current.mousePosition.x);

                current.Use();
            }
            else if (current.type == EventType.MouseDrag &&
                     current.button == 0 &&
                     selection.dragging)
            {
                SetSliderQuantity(
                    slider, selection,
                    current.mousePosition.x);

                current.Use();
            }
            else if (current.type == EventType.MouseUp &&
                     current.button == 0 &&
                     selection.dragging)
            {
                selection.dragging = false;
                current.Use();
            }
        }
        else
        {
            selection.dragging = false;
        }

        DrawRectangle(slider, emptySlotColor);

        float ratio = selection.maximum > 1
            ? (float)(selection.amount - 1) /
                (selection.maximum - 1)
            : 1f;

        DrawRectangle(
            new Rect(
                slider.x, slider.y,
                slider.width * ratio,
                slider.height),
            accentColor);

        float handleWidth = 10f;

        DrawRectangle(
            new Rect(
                slider.x +
                    ratio * (slider.width - handleWidth),
                slider.y - 3f,
                handleWidth,
                slider.height + 6f),
            accentColor);
    }

    private void SetSliderQuantity(
        Rect slider,
        QuantitySelection selection,
        float mouseX)
    {
        float position = Mathf.InverseLerp(
            slider.x, slider.xMax, mouseX);

        selection.amount = Mathf.Clamp(
            Mathf.RoundToInt(
                Mathf.Lerp(
                    1, selection.maximum, position)),
            1, selection.maximum);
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
            selected ? accentColor : borderColor);

        Rect inner = new Rect(
            slot.x + border,
            slot.y + border,
            slot.width - border * 2,
            slot.height - border * 2);

        Color background = selected
            ? selectedColor
            : occupied ? filledSlotColor : emptySlotColor;

        DrawRectangle(inner, background);

        if (!occupied)
            return;

        var entry = inventory.Items[index];

        float quantityHeight =
            Mathf.Min(19f, slot.height * 0.28f);

        itemStyle.fontSize = Mathf.Clamp(
            Mathf.RoundToInt(slot.width * 0.14f),
            8, 13);

        quantityStyle.fontSize = itemStyle.fontSize;

        Rect content = new Rect(
            slot.x + 4,
            slot.y + 3,
            slot.width - 8,
            slot.height - quantityHeight - 5);

        Rect iconArea = new Rect(
            slot.center.x - content.width / 2f,
            slot.center.y - content.height / 2f,
            content.width, content.height);

        if (content.width > 0 && content.height > 0)
        {
            if (!DrawIcon(iconArea, entry.item.icon))
            {
                GUI.Label(
                    content,
                    entry.item.itemName,
                    itemStyle);
            }
        }

        GUI.Label(
            new Rect(
                slot.x + 2,
                slot.yMax - quantityHeight,
                slot.width - 6,
                quantityHeight),
            $"x{entry.quantity}", quantityStyle);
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
                area.x + 1, area.y + 1,
                area.width - 2, area.height - 2),
            emptySlotColor);

        detailTitleStyle.fontSize = compact ? 12 : 17;
        detailTextStyle.fontSize = compact ? 9 : 13;
        useButtonStyle.fontSize = compact ? 9 : 12;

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
                "Empty Slot", detailTitleStyle);

            return;
        }

        var entry = inventory.Items[index];

        PlayerEquipment equipment =
            player.GetComponent<PlayerEquipment>();

        bool equippable =
            entry.item.category == ItemCategory.Equipment &&
            equipment != null;

        bool offHandLocked =
            equippable &&
            entry.item.equipmentSlot == EquipmentSlot.OffHand &&
            equipment.IsOffHandLocked();

        bool usable =
            !offHandLocked &&
            (equippable ||
             entry.item.useEffect != ItemUseEffect.None);

        bool droppable =
            entry.item.worldPrefab != null &&
            player.GetComponent<PlayerItemDrop>() != null;

        bool gamepadMode =
            player.currentControlScheme == "Gamepad";

        bool mouseAllowed =
            CanUseMouse(player) &&
            !quantities.ContainsKey(player);

        float buttonWidth = Mathf.Min(
            compact ? 55f : 85f,
            (area.width - pad * 2f) * 0.25f);

        float buttonGap = 5f;

        int buttonCount =
            (usable ? 1 : 0) +
            (droppable ? 1 : 0);

        float titleWidth =
            area.width - pad * 2 -
            buttonCount * (buttonWidth + buttonGap);

        GUI.Label(
            new Rect(
                area.x + pad, area.y + 3,
                Mathf.Max(1f, titleWidth), top),
            entry.item.itemName,
            detailTitleStyle);

        GUI.Label(
            new Rect(
                area.x + pad, area.y + top,
                area.width - pad * 2, infoHeight),
            $"Quantity: {entry.quantity}   |   " +
            $"Base Value: {entry.item.baseValue}",
            detailTextStyle);

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + top + infoHeight,
                area.width - pad * 2,
                area.height - top - infoHeight - 4),
            offHandLocked
                ? "Off Hand locked by a two-handed weapon."
                : entry.item.description,
            detailTextStyle);

        float buttonX = area.xMax - pad;

        if (droppable)
        {
            buttonX -= buttonWidth;

            Rect dropButton = new Rect(
                buttonX, area.y + 3,
                buttonWidth, top - 2f);

            string dropLabel =
                gamepadMode ? "[X] DROP" : "DROP";

            if (DrawButton(
                dropButton, dropLabel, mouseAllowed))
            {
                DropSlot(player, index);
                return;
            }

            buttonX -= buttonGap;
        }

        if (usable)
        {
            buttonX -= buttonWidth;

            Rect useButton = new Rect(
                buttonX, area.y + 3,
                buttonWidth, top - 2f);

            string useLabel = equippable
                ? (gamepadMode ? "[A] EQUIP" : "EQUIP")
                : (gamepadMode ? "[A] USE" : "USE");

            if (DrawButton(
                useButton, useLabel, mouseAllowed))
            {
                UseSlot(player, index);
            }
        }
    }

    private void DrawEquipmentSlot(
        Rect area,
        EquipmentSlot slot,
        ItemData item,
        bool locked,
        bool selected,
        bool compact)
    {
        float border = selected ? 2f : 1f;

        DrawRectangle(
            area,
            selected ? accentColor : borderColor);

        DrawRectangle(
            new Rect(
                area.x + border,
                area.y + border,
                Mathf.Max(1f, area.width - 2f * border),
                Mathf.Max(1f, area.height - 2f * border)),
            locked
                ? emptySlotColor
                : selected
                    ? selectedColor
                    : item != null
                        ? filledSlotColor
                        : emptySlotColor);

        float labelHeight =
            Mathf.Min(compact ? 14f : 21f, area.height);

        GUI.Label(
            new Rect(
                area.x + 2f, area.y,
                area.width - 4f, labelHeight),
            slot == EquipmentSlot.MainHand
                ? "Main Hand"
                : "Off Hand",
            textStyle);

        Rect iconArea = new Rect(
            area.x + 5f,
            area.y + labelHeight,
            area.width - 10f,
            area.height - labelHeight - 4f);

        if (iconArea.width <= 0 ||
            iconArea.height <= 0)
            return;

        if (locked)
        {
            GUI.Label(
                iconArea, "LOCKED", textStyle);
        }
        else if (item == null)
        {
            GUI.Label(
                iconArea, "Empty", textStyle);
        }
        else if (!DrawIcon(iconArea, item.icon))
        {
            itemStyle.fontSize = compact ? 9 : 13;

            GUI.Label(
                iconArea, item.itemName, itemStyle);
        }
    }

    private void DrawEquipmentDetails(
        Rect area,
        PlayerInput player,
        PlayerEquipment equipment,
        EquipmentSlot slot,
        int selected,
        bool compact)
    {
        DrawRectangle(area, borderColor);

        DrawRectangle(
            new Rect(
                area.x + 1, area.y + 1,
                area.width - 2, area.height - 2),
            emptySlotColor);

        detailTitleStyle.fontSize = compact ? 12 : 17;
        detailTextStyle.fontSize = compact ? 9 : 13;
        useButtonStyle.fontSize = compact ? 9 : 12;

        float pad = compact ? 5f : 10f;
        float top = compact ? 18f : 25f;

        ItemData item =
            equipment.GetEquippedItem(slot);

        string slotName =
            slot == EquipmentSlot.MainHand
                ? "Main Hand"
                : "Off Hand";

        if (slot == EquipmentSlot.OffHand &&
            equipment.IsOffHandLocked())
        {
            GUI.Label(
                new Rect(
                    area.x + pad,
                    area.y + 3,
                    area.width - pad * 2,
                    top),
                "Off Hand — Locked",
                detailTitleStyle);

            GUI.Label(
                new Rect(
                    area.x + pad,
                    area.y + top,
                    area.width - pad * 2,
                    Mathf.Max(1f, area.height - top - 4f)),
                "Two-handed weapon equipped.",
                detailTextStyle);

            return;
        }

        if (item == null)
        {
            GUI.Label(
                new Rect(
                    area.x + pad,
                    area.y + 3,
                    area.width - pad * 2,
                    top),
                slotName + " — Empty",
                detailTitleStyle);

            return;
        }

        float buttonWidth = Mathf.Min(
            compact ? 95f : 120f,
            area.width * 0.42f);

        Rect button = new Rect(
            area.xMax - pad - buttonWidth,
            area.y + 3,
            buttonWidth,
            top - 2f);

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + 3,
                Mathf.Max(
                    1f,
                    button.x - area.x - pad - 5f),
                top),
            item.itemName,
            detailTitleStyle);

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + top,
                area.width - pad * 2,
                top),
            slotName + (item.twoHanded
                ? " | Two-handed"
                : " | Equipped"),
            detailTextStyle);

        GUI.Label(
            new Rect(
                area.x + pad,
                area.y + top * 2,
                area.width - pad * 2,
                Mathf.Max(
                    1f,
                    area.height - top * 2 - 4)),
            item.description,
            detailTextStyle);

        bool mouseAllowed =
            CanUseMouse(player) &&
            !quantities.ContainsKey(player);

        if (DrawButton(
            button,
            player.currentControlScheme == "Gamepad"
                ? "[A] UNEQUIP"
                : "UNEQUIP",
            mouseAllowed))
        {
            UseSlot(player, selected);
        }
    }

    private bool DrawButton(
        Rect button,
        string label,
        bool mouseAllowed)
    {
        DrawRectangle(button, accentColor);

        DrawRectangle(
            new Rect(
                button.x + 1,
                button.y + 1,
                button.width - 2,
                button.height - 2),
            selectedColor);

        GUI.Label(button, label, useButtonStyle);

        Event currentEvent = Event.current;

        if (mouseAllowed &&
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
            source.height / texture.height);

        float scale = Mathf.Min(
            area.width / source.width,
            area.height / source.height);

        float width = source.width * scale;
        float height = source.height * scale;

        Rect destination = new Rect(
            area.x + (area.width - width) / 2f,
            area.y + (area.height - height) / 2f,
            width, height);

        GUI.DrawTextureWithTexCoords(
            destination, texture, uv);

        return true;
    }
}