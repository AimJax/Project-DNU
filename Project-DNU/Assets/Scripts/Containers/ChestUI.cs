using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Scripting.LifecycleManagement;

[DefaultExecutionOrder(-90)]
public class ChestUI : MonoBehaviour
{
    [NoAutoStaticsCleanup]
    private static ChestUI instance;

    private const int Columns = 4;

    private sealed class ChestSession
    {
        public NetworkChest chest;
        public bool taking = true;
        public int chestIndex;
        public int inventoryIndex;
        public int openedFrame;

        public int Selected
        {
            get => taking ? chestIndex : inventoryIndex;

            set
            {
                if (taking)
                    chestIndex = value;
                else
                    inventoryIndex = value;
            }
        }
    }

    private readonly Dictionary<PlayerInput, ChestSession>
        openedChests = new();

    private readonly List<PlayerInput> closeQueue = new();

    private readonly Color panelColor =
        new Color(0.065f, 0.075f, 0.085f, 0.98f);

    private readonly Color borderColor =
        new Color(0.45f, 0.38f, 0.25f, 1f);

    private readonly Color emptyColor =
        new Color(0.11f, 0.12f, 0.13f, 1f);

    private readonly Color filledColor =
        new Color(0.20f, 0.19f, 0.16f, 1f);

    private readonly Color selectedColor =
        new Color(0.32f, 0.26f, 0.16f, 1f);

    private readonly Color accentColor =
        new Color(0.77f, 0.65f, 0.42f, 1f);

    private GUIStyle titleStyle;
    private GUIStyle headingStyle;
    private GUIStyle itemStyle;
    private GUIStyle quantityStyle;
    private GUIStyle footerStyle;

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

        if (!PlayerInteraction.CanControlPlayer(player))
            return;

        if (!chest.CanInteract(player.transform))
            return;

        if (InventoryMenuFocus.IsOpen(
            player,
            InventoryMenuFocus.Menu.Chest))
            return;

        if (!InventoryMenuFocus.Open(
            player,
            InventoryMenuFocus.Menu.Chest))
            return;

        instance.openedChests[player] =
            new ChestSession
            {
                chest = chest,
                openedFrame = Time.frameCount
            };
    }

    private void CloseChest(PlayerInput player)
    {
        openedChests.Remove(player);

        InventoryMenuFocus.Close(
            player,
            InventoryMenuFocus.Menu.Chest
        );
    }

    private void OnDisable()
    {
        openedChests.Clear();

        InventoryMenuFocus.CloseAll(
            InventoryMenuFocus.Menu.Chest
        );
    }

    private void Update()
    {
        closeQueue.Clear();

        foreach (var entry in openedChests)
        {
            PlayerInput player = entry.Key;
            ChestSession session = entry.Value;
            NetworkChest chest = session.chest;

            if (player == null ||
                chest == null ||
                !PlayerInteraction.CanControlPlayer(player) ||
                !InventoryMenuFocus.IsOpen(
                    player,
                    InventoryMenuFocus.Menu.Chest) ||
                !chest.CanInteract(player.transform))
            {
                closeQueue.Add(player);
                continue;
            }

            if (session.openedFrame == Time.frameCount)
                continue;

            bool gamepadMode =
                player.currentControlScheme == "Gamepad";

            foreach (InputDevice device in player.devices)
            {
                if (!gamepadMode &&
                    device is Keyboard keyboard)
                {
                    if (keyboard.eKey.wasPressedThisFrame)
                    {
                        closeQueue.Add(player);
                        break;
                    }

                    if (keyboard.leftArrowKey.wasPressedThisFrame)
                        MoveSelection(player, session, -1, 0);

                    else if (keyboard.rightArrowKey.wasPressedThisFrame)
                        MoveSelection(player, session, 1, 0);

                    else if (keyboard.upArrowKey.wasPressedThisFrame)
                        MoveSelection(player, session, 0, -1);

                    else if (keyboard.downArrowKey.wasPressedThisFrame)
                        MoveSelection(player, session, 0, 1);
                }

                if (!gamepadMode ||
                    device is not Gamepad gamepad)
                    continue;

                if (gamepad.buttonEast.wasPressedThisFrame)
                {
                    closeQueue.Add(player);
                    break;
                }

                bool debugCombination =
                    gamepad.leftStickButton.isPressed &&
                    gamepad.rightStickButton.isPressed;

                if (debugCombination)
                    continue;

                if (gamepad.dpad.left.wasPressedThisFrame)
                    MoveSelection(player, session, -1, 0);

                else if (gamepad.dpad.right.wasPressedThisFrame)
                    MoveSelection(player, session, 1, 0);

                else if (gamepad.dpad.up.wasPressedThisFrame)
                    MoveSelection(player, session, 0, -1);

                else if (gamepad.dpad.down.wasPressedThisFrame)
                    MoveSelection(player, session, 0, 1);

                if (gamepad.buttonSouth.wasPressedThisFrame)
                    TransferSelected(player, session);
            }
        }

        foreach (PlayerInput player in closeQueue)
            CloseChest(player);

        InventoryMenuFocus.RefreshCursor();
    }

    private PlayerInventory GetSource(
        PlayerInput player,
        ChestSession session)
    {
        if (session.taking)
            return session.chest.Storage;

        return player.GetComponent<PlayerInventory>();
    }

    private int GetSlotCount(
        PlayerInput player,
        ChestSession session,
        bool taking)
    {
        if (taking)
        {
            return session.chest != null &&
                   session.chest.Storage != null
                ? Mathf.Max(1, session.chest.maxSlots)
                : 0;
        }

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        return inventory != null
            ? Mathf.Max(1, inventory.maxSlots)
            : 0;
    }

    private void MoveSelection(
        PlayerInput player,
        ChestSession session,
        int horizontal,
        int vertical)
    {
        int maxSlots = GetSlotCount(
            player,
            session,
            session.taking
        );

        if (maxSlots <= 0)
            return;

        session.Selected = Mathf.Clamp(
            session.Selected,
            0,
            maxSlots - 1
        );

        int row = session.Selected / Columns;
        int column = session.Selected % Columns;
        int rowStart = row * Columns;

        int columnsInRow = Mathf.Min(
            Columns,
            maxSlots - rowStart
        );

        if (horizontal > 0 &&
            session.taking &&
            column == columnsInRow - 1)
        {
            SwitchPanel(player, session, false, row);
            return;
        }

        if (horizontal < 0 &&
            !session.taking &&
            column == 0)
        {
            SwitchPanel(player, session, true, row);
            return;
        }

        int targetRow = row + vertical;
        int targetColumn = column + horizontal;

        if (targetRow < 0 ||
            targetColumn < 0 ||
            targetColumn >= Columns)
            return;

        int targetRowStart = targetRow * Columns;

        if (targetRowStart >= maxSlots)
            return;

        int targetColumns = Mathf.Min(
            Columns,
            maxSlots - targetRowStart
        );

        if (vertical != 0)
        {
            targetColumn = Mathf.Min(
                targetColumn,
                targetColumns - 1
            );
        }

        if (targetColumn >= targetColumns)
            return;

        int targetIndex =
            targetRowStart + targetColumn;

        if (targetIndex >= 0 &&
            targetIndex < maxSlots)
        {
            session.Selected = targetIndex;
        }
    }

    private void SwitchPanel(
        PlayerInput player,
        ChestSession session,
        bool taking,
        int row)
    {
        int targetSlots = GetSlotCount(
            player,
            session,
            taking
        );

        if (targetSlots <= 0)
            return;

        int targetRows = Mathf.CeilToInt(
            targetSlots / (float)Columns
        );

        row = Mathf.Clamp(
            row,
            0,
            targetRows - 1
        );

        int rowStart = row * Columns;

        int columnsInRow = Mathf.Min(
            Columns,
            targetSlots - rowStart
        );

        int column = taking
            ? columnsInRow - 1
            : 0;

        session.taking = taking;
        session.Selected = rowStart + column;
    }

    private void TransferSelected(
        PlayerInput player,
        ChestSession session)
    {
        if (!PlayerInteraction.CanControlPlayer(player))
            return;

        if (!InventoryMenuFocus.IsOpen(
            player,
            InventoryMenuFocus.Menu.Chest))
            return;

        if (session.chest == null ||
            !session.chest.CanInteract(player.transform))
            return;

        PlayerInventory source =
            GetSource(player, session);

        if (source == null)
            return;

        int index = session.Selected;

        if (index < 0 ||
            index >= source.Items.Count)
            return;

        var entry = source.Items[index];

        if (entry == null ||
            entry.item == null ||
            entry.stackID == 0 ||
            entry.quantity <= 0)
            return;

        ulong stackID = entry.stackID;
        ItemData item = entry.item;

        if (session.taking)
        {
            session.chest.TakeItem(
                player,
                stackID,
                item,
                1
            );
        }
        else
        {
            session.chest.DepositItem(
                player,
                stackID,
                item,
                1
            );
        }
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

        headingStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };

        headingStyle.normal.textColor = Color.white;

        itemStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true,
            clipping = TextClipping.Clip
        };

        itemStyle.normal.textColor = Color.white;

        quantityStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleRight,
            fontStyle = FontStyle.Bold
        };

        quantityStyle.normal.textColor = accentColor;

        footerStyle = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true
        };

        footerStyle.normal.textColor =
            new Color(0.87f, 0.87f, 0.84f);
    }

    private void OnGUI()
    {
        InitializeStyles();

        foreach (var entry in openedChests)
        {
            PlayerInput player = entry.Key;
            ChestSession session = entry.Value;

            if (player == null ||
                session.chest == null)
                continue;

            if (!InventoryMenuFocus.IsOpen(
                player,
                InventoryMenuFocus.Menu.Chest))
                continue;

            if (!session.chest.CanInteract(
                player.transform))
                continue;

            DrawChest(player, session);
        }
    }

    private void DrawRectangle(
        Rect rect,
        Color color)
    {
        Color previous = GUI.color;

        GUI.color = color;

        GUI.DrawTexture(
            rect,
            Texture2D.whiteTexture
        );

        GUI.color = previous;
    }

    private void DrawChest(
        PlayerInput player,
        ChestSession session)
    {
        Camera cam = player.camera;

        if (cam == null || !cam.enabled)
            return;

        PlayerInventory inventory =
            player.GetComponent<PlayerInventory>();

        if (inventory == null)
            return;

        NetworkChest chest = session.chest;
        Rect viewport = cam.pixelRect;

        float width = Mathf.Min(
            900f,
            viewport.width * 0.94f
        );

        float height = Mathf.Min(
            500f,
            viewport.height * 0.90f
        );

        if (width < 180 || height < 180)
            return;

        bool compact =
            width < 620f || height < 360f;

        float pad = compact ? 7f : 16f;
        float header = compact ? 48f : 70f;
        float footer = compact ? 38f : 44f;

        float x = viewport.x +
            (viewport.width - width) / 2f;

        float y = Screen.height -
            viewport.yMax +
            (viewport.height - height) / 2f;

        float panelWidth =
            (width - pad * 3f) / 2f;

        float contentHeight =
            height - header - footer;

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
        headingStyle.fontSize = compact ? 10 : 14;
        footerStyle.fontSize = compact ? 9 : 12;

        GUI.Label(
            new Rect(
                0, 4, width,
                compact ? 23 : 35),
            chest.chestName.ToUpper(),
            titleStyle
        );

        int chestCount = chest.Storage != null
            ? chest.Storage.Items.Count
            : 0;

        headingStyle.normal.textColor =
            session.taking ? accentColor : Color.white;

        GUI.Label(
            new Rect(
                pad,
                compact ? 26 : 40,
                panelWidth,
                22),
            $"CHEST {chestCount}/{chest.maxSlots}",
            headingStyle
        );

        headingStyle.normal.textColor =
            session.taking ? Color.white : accentColor;

        GUI.Label(
            new Rect(
                pad * 2 + panelWidth,
                compact ? 26 : 40,
                panelWidth,
                22),
            $"INVENTORY {inventory.Items.Count}/" +
            $"{inventory.maxSlots}",
            headingStyle
        );

        headingStyle.normal.textColor = Color.white;

        DrawSlots(
            new Rect(
                pad,
                header,
                panelWidth,
                contentHeight),
            chest.Storage,
            chest.maxSlots,
            player,
            session,
            true
        );

        DrawSlots(
            new Rect(
                pad * 2 + panelWidth,
                header,
                panelWidth,
                contentHeight),
            inventory,
            inventory.maxSlots,
            player,
            session,
            false
        );

        string controls =
            player.currentControlScheme == "Gamepad"
                ? "[D-pad] Navigate   [A] Transfer   [B] Close"
                : "[Left Click] Transfer 1 item   [E] Close";

        GUI.Label(
            new Rect(
                pad,
                height - footer,
                width - pad * 2,
                footer),
            controls,
            footerStyle
        );

        GUI.EndGroup();
    }

    private void DrawSlots(
        Rect area,
        PlayerInventory inventory,
        int maxSlots,
        PlayerInput player,
        ChestSession session,
        bool taking)
    {
        maxSlots = Mathf.Max(1, maxSlots);

        int rows = Mathf.CeilToInt(
            maxSlots / (float)Columns
        );

        float gap = 4f;

        float slotWidth = Mathf.Min(
            (area.width - gap * (Columns - 1))
                / Columns,

            ((area.height - gap * (rows - 1))
                / rows) * 1.25f
        );

        float slotHeight = slotWidth / 1.25f;

        if (slotWidth <= 4 ||
            slotHeight <= 4)
            return;

        float gridWidth =
            Columns * slotWidth +
            gap * (Columns - 1);

        float gridHeight =
            rows * slotHeight +
            gap * (rows - 1);

        float startX =
            area.x + (area.width - gridWidth) / 2f;

        float startY =
            area.y + (area.height - gridHeight) / 2f;

        bool mouseAllowed = CanUseMouse(player);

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

            bool selected =
                session.taking == taking &&
                session.Selected == i;

            bool occupied =
                inventory != null &&
                i < inventory.Items.Count &&
                inventory.Items[i] != null &&
                inventory.Items[i].item != null &&
                inventory.Items[i].quantity > 0;

            float border = selected ? 2f : 1f;

            DrawRectangle(
                slot,
                selected ? accentColor : borderColor
            );

            DrawRectangle(
                new Rect(
                    slot.x + border,
                    slot.y + border,
                    slot.width - border * 2,
                    slot.height - border * 2
                ),
                selected
                    ? selectedColor
                    : occupied
                        ? filledColor
                        : emptyColor
            );

            Event currentEvent = Event.current;

            if (mouseAllowed &&
                currentEvent.type == EventType.MouseDown &&
                currentEvent.button == 0 &&
                slot.Contains(currentEvent.mousePosition))
            {
                session.taking = taking;
                session.Selected = i;

                currentEvent.Use();

                TransferSelected(player, session);

                return;
            }

            if (!occupied)
                continue;

            var item = inventory.Items[i];

            itemStyle.fontSize = Mathf.Clamp(
                Mathf.RoundToInt(slot.width * 0.16f),
                8, 13
            );

            quantityStyle.fontSize =
                itemStyle.fontSize;

            float quantityHeight = Mathf.Min(
                19f,
                slot.height * 0.30f
            );

            Rect content = new Rect(
                slot.x + 3,
                slot.y + 3,
                slot.width - 6,
                Mathf.Max(
                    0,
                    slot.height - quantityHeight - 5
                )
            );

            // Centered item icon.

            Rect iconArea = new Rect(
                slot.center.x - content.width / 2f,
                slot.center.y - content.height / 2f,
                content.width,
                content.height
            );

            if (content.width > 0 &&
                content.height > 0)
            {
                if (!DrawIcon(iconArea, item.item.icon))
                {
                    GUI.Label(
                        content,
                        item.item.itemName,
                        itemStyle
                    );
                }
            }

            // Quantity in bottom-right corner.

            GUI.Label(
                new Rect(
                    slot.x + 2,
                    slot.yMax - quantityHeight,
                    slot.width - 6,
                    quantityHeight
                ),
                $"x{item.quantity}",
                quantityStyle
            );
        }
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