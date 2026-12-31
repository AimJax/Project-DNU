using UnityEngine;
using UnityEngine.InputSystem;

public static class InteractionPrompt
{
    // Original prompt for doors and chests.

    public static void Draw(
        PlayerInput player,
        string action)
    {
        if (player == null)
            return;

        Camera cam = player.camera;

        if (cam == null || !cam.enabled)
            return;

        bool usingGamepad =
            player.currentControlScheme == "Gamepad";

        string button = usingGamepad
            ? "[X / Square]"
            : "[E]";

        Rect viewport = cam.pixelRect;

        float width = Mathf.Min(
            280f, viewport.width - 12f
        );

        if (width <= 0f)
            return;

        float x = viewport.x +
            (viewport.width - width) / 2f;

        float y = Screen.height -
            viewport.yMax +
            viewport.height * 0.75f;

        GUIStyle style = new GUIStyle(GUI.skin.box);

        style.fontSize = 18;
        style.alignment = TextAnchor.MiddleCenter;
        style.normal.textColor = Color.white;

        GUI.Box(
            new Rect(x, y, width, 45f),
            button + " " + action,
            style
        );
    }

    // Floating item name.

    public static void DrawPickup(
        PlayerInput player,
        NetworkItemPickup pickup)
    {
        if (player == null ||
            pickup == null ||
            pickup.item == null)
            return;

        if (Event.current.type != EventType.Repaint)
            return;

        Camera cam = player.camera;

        if (cam == null || !cam.enabled)
            return;

        Vector3 worldPosition =
            GetPickupPromptPosition(pickup);

        Vector3 screenPosition =
            cam.WorldToScreenPoint(worldPosition);

        if (screenPosition.z <= 0f)
            return;

        Rect viewport = cam.pixelRect;

        if (!viewport.Contains(
            new Vector2(
                screenPosition.x,
                screenPosition.y)))
            return;

        bool compact =
            viewport.width < 600f ||
            viewport.height < 400f;

        string itemName = pickup.item.itemName;

        GUIStyle style = new GUIStyle(GUI.skin.label)
        {
            fontSize = compact ? 12 : 16,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = false,
            clipping = TextClipping.Clip
        };

        GUIContent content = new GUIContent(itemName);

        Vector2 textSize = style.CalcSize(content);

        float width = Mathf.Min(
            textSize.x + 12f,
            viewport.width - 8f
        );

        float height = compact ? 22f : 28f;

        if (width <= 0f)
            return;

        Rect rect = new Rect(
            screenPosition.x - width / 2f,
            Screen.height - screenPosition.y - height,
            width,
            height
        );

        Rect guiViewport = new Rect(
            viewport.x,
            Screen.height - viewport.yMax,
            viewport.width,
            viewport.height
        );

        // Keep prompts inside each player's viewport.

        if (rect.xMin < guiViewport.xMin ||
            rect.xMax > guiViewport.xMax ||
            rect.yMin < guiViewport.yMin ||
            rect.yMax > guiViewport.yMax)
            return;

        Color previousColor = GUI.color;

        GUI.color = Color.white;

        // Dark text outline.

        style.normal.textColor = Color.black;

        GUI.Label(
            new Rect(
                rect.x - 1,
                rect.y,
                rect.width,
                rect.height),
            content,
            style
        );

        GUI.Label(
            new Rect(
                rect.x + 1,
                rect.y,
                rect.width,
                rect.height),
            content,
            style
        );

        GUI.Label(
            new Rect(
                rect.x,
                rect.y - 1,
                rect.width,
                rect.height),
            content,
            style
        );

        GUI.Label(
            new Rect(
                rect.x,
                rect.y + 1,
                rect.width,
                rect.height),
            content,
            style
        );

        // Main item name.

        style.normal.textColor = new Color(
            0.95f,
            0.90f,
            0.80f
        );

        GUI.Label(
            rect,
            content,
            style
        );

        GUI.color = previousColor;
    }

    private static Vector3 GetPickupPromptPosition(
        NetworkItemPickup pickup)
    {
        Renderer[] renderers =
            pickup.GetComponentsInChildren<Renderer>();

        Bounds bounds = new Bounds();

        bool found = false;

        foreach (Renderer renderer in renderers)
        {
            if (!renderer.enabled ||
                !renderer.gameObject.activeInHierarchy)
                continue;

            if (!found)
            {
                bounds = renderer.bounds;
                found = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (!found)
        {
            return pickup.transform.position +
                   Vector3.up * 0.3f;
        }

        return new Vector3(
            bounds.center.x,
            bounds.max.y + 0.08f,
            bounds.center.z
        );
    }
}