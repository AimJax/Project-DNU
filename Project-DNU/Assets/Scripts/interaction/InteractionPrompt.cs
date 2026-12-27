
using UnityEngine;
using UnityEngine.InputSystem;

public static class InteractionPrompt
{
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
            280f, viewport.width - 12f);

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
}
