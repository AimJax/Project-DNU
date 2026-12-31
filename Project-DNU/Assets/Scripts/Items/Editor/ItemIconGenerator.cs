#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public class ItemIconGenerator : EditorWindow
{
    private GameObject sourcePrefab;
    private ItemData targetItem;

    private const int Resolution = 128;

    private float yaw = 25f;
    private float pitch = 12f;
    private float padding = 1.12f;
    private float brightness = 1.2f;

    [MenuItem("DNU/Tools/Item Icon Generator")]
    private static void OpenWindow()
    {
        var window = GetWindow<ItemIconGenerator>(
            "Item Icon Generator"
        );

        window.minSize = new Vector2(350, 250);

        window.sourcePrefab =
            AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Items/Consumables/HealthPotion/" +
                "PF_HealthPotion.prefab"
            );

        window.targetItem =
            AssetDatabase.LoadAssetAtPath<ItemData>(
                "Assets/ItemDatabase/HealthPotion.asset"
            );

        window.Show();
    }

    private void OnGUI()
    {
        EditorGUILayout.LabelField(
            "DNU Item Icon Generator V2",
            EditorStyles.boldLabel
        );

        EditorGUILayout.Space();

        sourcePrefab = (GameObject)
            EditorGUILayout.ObjectField(
                "Source Prefab",
                sourcePrefab,
                typeof(GameObject),
                false
            );

        targetItem = (ItemData)
            EditorGUILayout.ObjectField(
                "Target Item",
                targetItem,
                typeof(ItemData),
                false
            );

        EditorGUILayout.Space();

        yaw = EditorGUILayout.Slider(
            "Horizontal Angle", yaw, -180f, 180f
        );

        pitch = EditorGUILayout.Slider(
            "Vertical Angle", pitch, -45f, 45f
        );

        padding = EditorGUILayout.Slider(
            "Padding", padding, 1.05f, 2f
        );

        brightness = EditorGUILayout.Slider(
            "Brightness", brightness, 0.5f, 2f
        );

        EditorGUILayout.Space();

        using (new EditorGUI.DisabledScope(
            sourcePrefab == null ||
            targetItem == null ||
            EditorApplication.isPlayingOrWillChangePlaymode))
        {
            if (GUILayout.Button(
                "Generate Icon", GUILayout.Height(32)))
            {
                GenerateIcon();
            }
        }

        if (targetItem != null && targetItem.icon != null)
        {
            EditorGUILayout.Space();

            EditorGUILayout.LabelField(
                "Current Icon",
                EditorStyles.boldLabel
            );

            Rect rect = GUILayoutUtility.GetRect(
                128, 128,
                GUILayout.Width(128),
                GUILayout.Height(128)
            );

            EditorGUI.DrawTextureTransparent(
                rect,
                targetItem.icon.texture,
                ScaleMode.ScaleToFit
            );
        }
    }

    private void GenerateIcon()
    {
        PreviewRenderUtility preview = null;
        Texture2D icon = null;

        try
        {
            if (sourcePrefab.GetComponentsInChildren<
                MonoBehaviour>(true).Length > 0)
            {
                throw new Exception(
                    "Use a visual-only prefab without scripts."
                );
            }

            preview = new PreviewRenderUtility();

            GameObject model =
                preview.InstantiatePrefabInScene(sourcePrefab);

            model.transform.position = Vector3.zero;
            model.transform.rotation = Quaternion.identity;

            Renderer[] renderers =
                model.GetComponentsInChildren<Renderer>();

            Bounds bounds = new Bounds();
            bool found = false;

            foreach (Renderer renderer in renderers)
            {
                if (!renderer.enabled)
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

            if (!found || bounds.size.sqrMagnitude < 0.000001f)
                throw new Exception("No visible mesh found.");

            Camera camera = preview.camera;

            Quaternion rotation = Quaternion.Euler(
                pitch, yaw, 0f
            );

            Vector3 direction =
                rotation * Vector3.forward;

            float distance = Mathf.Max(
                bounds.size.magnitude * 3f, 0.1f
            );

            camera.transform.position =
                bounds.center - direction * distance;

            camera.transform.rotation = rotation;

            camera.orthographic = true;
            camera.aspect = 1f;

            camera.orthographicSize =
                GetOrthographicSize(bounds, rotation)
                * padding;

            camera.nearClipPlane = Mathf.Max(
                0.001f, distance * 0.01f
            );

            camera.farClipPlane = distance * 3f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.allowHDR = false;
            camera.allowMSAA = false;

            preview.ambientColor =
                new Color(0.55f, 0.55f, 0.55f);

            preview.lights[0].intensity =
                1.5f * brightness;

            preview.lights[0].transform.rotation =
                rotation * Quaternion.Euler(35f, -35f, 0f);

            preview.lights[1].intensity =
                0.65f * brightness;

            preview.lights[1].transform.rotation =
                rotation * Quaternion.Euler(15f, 145f, 0f);

            Color32[] black = RenderPixels(
                preview, Color.black
            );

            Color32[] white = RenderPixels(
                preview, Color.white
            );

            Color32[] pixels = new Color32[black.Length];

            int visiblePixels = 0;
            int transparentPixels = 0;

            for (int i = 0; i < pixels.Length; i++)
            {
                float difference =
                    (
                        Mathf.Abs(white[i].r - black[i].r) +
                        Mathf.Abs(white[i].g - black[i].g) +
                        Mathf.Abs(white[i].b - black[i].b)
                    ) / 765f;

                if (difference > 0.5f)
                {
                    pixels[i] = new Color32(0, 0, 0, 0);
                    transparentPixels++;
                }
                else
                {
                    pixels[i] = new Color32(
                        black[i].r,
                        black[i].g,
                        black[i].b,
                        255
                    );

                    visiblePixels++;
                }
            }

            if (visiblePixels == 0 ||
                transparentPixels == 0 ||
                pixels[0].a != 0)
            {
                throw new Exception(
                    "Transparent render failed. " +
                    "Existing icon was not changed."
                );
            }

            icon = new Texture2D(
                Resolution,
                Resolution,
                TextureFormat.RGBA32,
                false
            );

            icon.SetPixels32(pixels);
            icon.Apply();

            SaveIcon(icon);

            Repaint();
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "[DNU Icon] " + exception.Message
            );
        }
        finally
        {
            if (preview != null)
                preview.Cleanup();

            if (icon != null)
                DestroyImmediate(icon);
        }
    }

    private static float GetOrthographicSize(
        Bounds bounds,
        Quaternion rotation)
    {
        Vector3 right = rotation * Vector3.right;
        Vector3 up = rotation * Vector3.up;

        Vector3 extents = bounds.extents;

        float size = 0f;

        for (int x = -1; x <= 1; x += 2)
        {
            for (int y = -1; y <= 1; y += 2)
            {
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 corner = new Vector3(
                        extents.x * x,
                        extents.y * y,
                        extents.z * z
                    );

                    size = Mathf.Max(
                        size,
                        Mathf.Abs(Vector3.Dot(corner, right)),
                        Mathf.Abs(Vector3.Dot(corner, up))
                    );
                }
            }
        }

        return Mathf.Max(size, 0.001f);
    }

    private static Color32[] RenderPixels(
        PreviewRenderUtility preview,
        Color background)
    {
        preview.camera.backgroundColor = background;

        preview.BeginPreview(
            new Rect(0, 0, Resolution, Resolution),
            GUIStyle.none
        );

        Texture rendered = null;

        try
        {
            preview.Render(true, false);
        }
        finally
        {
            rendered = preview.EndPreview();
        }

        RenderTexture temporary =
            RenderTexture.GetTemporary(
                Resolution,
                Resolution,
                0,
                RenderTextureFormat.ARGB32
            );

        RenderTexture previous = RenderTexture.active;

        Texture2D readable = new Texture2D(
            Resolution,
            Resolution,
            TextureFormat.RGBA32,
            false
        );

        try
        {
            Graphics.Blit(rendered, temporary);

            RenderTexture.active = temporary;

            readable.ReadPixels(
                new Rect(0, 0, Resolution, Resolution),
                0, 0
            );

            readable.Apply();

            return readable.GetPixels32();
        }
        finally
        {
            RenderTexture.active = previous;

            RenderTexture.ReleaseTemporary(temporary);

            DestroyImmediate(readable);
        }
    }

    private void SaveIcon(Texture2D icon)
    {
        string prefabPath =
            AssetDatabase.GetAssetPath(sourcePrefab);

        string directory =
            Path.GetDirectoryName(prefabPath)
                .Replace("\\", "/");

        string path =
            directory + "/ICO_" +
            targetItem.name + ".png";

        string existingIconPath =
            targetItem.icon != null
            ? AssetDatabase.GetAssetPath(targetItem.icon)
            : "";

        if (File.Exists(path) && existingIconPath != path)
        {
            path = AssetDatabase.GenerateUniqueAssetPath(path);
        }

        File.WriteAllBytes(path, icon.EncodeToPNG());

        AssetDatabase.ImportAsset(
            path,
            ImportAssetOptions.ForceSynchronousImport
        );

        TextureImporter importer =
            AssetImporter.GetAtPath(path) as TextureImporter;

        if (importer == null)
            throw new Exception("Texture import failed.");

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.alphaIsTransparency = true;
        importer.mipmapEnabled = false;
        importer.filterMode = FilterMode.Point;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.textureCompression =
            TextureImporterCompression.Uncompressed;

        importer.SaveAndReimport();

        Sprite sprite =
            AssetDatabase.LoadAssetAtPath<Sprite>(path);

        if (sprite == null)
            throw new Exception("Sprite import failed.");

        Undo.RecordObject(targetItem, "Assign Item Icon");

        targetItem.icon = sprite;

        EditorUtility.SetDirty(targetItem);
        AssetDatabase.SaveAssets();

        Debug.Log("[DNU Icon] V2 Generated: " + path);

        EditorGUIUtility.PingObject(sprite);
    }
}
#endif