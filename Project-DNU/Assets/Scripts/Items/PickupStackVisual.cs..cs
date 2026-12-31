using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkItemPickup))]
public class PickupStackVisual : MonoBehaviour
{
    [Header("Visual Settings")]
    [SerializeField]
    private Transform visualRoot;

    [SerializeField, Min(0.01f)]
    private float spacing = 0.14f;

    private NetworkItemPickup pickup;
    private Renderer visualRenderer;

    private readonly List<Transform> visuals = new();

    private Vector3 originalPosition;
    private Quaternion originalRotation;
    private Vector3 originalScale;

    private int displayedQuantity = -1;

    private void Awake()
    {
        pickup = GetComponent<NetworkItemPickup>();

        if (visualRoot == null)
        {
            Debug.LogWarning(
                "[DNU Stack Visual] Visual Root is missing.",
                this
            );

            enabled = false;
            return;
        }

        if (visualRoot.parent != transform ||
            visualRoot.GetComponentInChildren<NetworkItemPickup>(true)
                != null ||
            visualRoot.GetComponentInChildren<Unity.Netcode.NetworkObject>(true)
                != null)
        {
            Debug.LogWarning(
                "[DNU Stack Visual] Assign a visual-only child.",
                this
            );

            enabled = false;
            return;
        }

        visualRenderer =
            visualRoot.GetComponentInChildren<Renderer>();

        if (visualRenderer == null)
        {
            enabled = false;
            return;
        }

        originalPosition = visualRoot.localPosition;
        originalRotation = visualRoot.localRotation;
        originalScale = visualRoot.localScale;

        visuals.Add(visualRoot);
    }

    private void LateUpdate()
    {
        if (pickup == null ||
            visualRoot == null ||
            visualRenderer == null ||
            !visualRenderer.enabled)
            return;

        int quantity = pickup.CurrentQuantity;

        if (quantity <= 0 ||
            displayedQuantity == quantity)
            return;

        RebuildVisuals(quantity);
    }

    private void RebuildVisuals(int quantity)
    {
        // Remove extra visual objects if necessary.

        while (visuals.Count > quantity)
        {
            int lastIndex = visuals.Count - 1;

            Transform extra = visuals[lastIndex];

            visuals.RemoveAt(lastIndex);

            if (extra != null && extra != visualRoot)
            {
                extra.gameObject.SetActive(false);
                Destroy(extra.gameObject);
            }
        }

        // Generate additional visual-only objects.

        while (visuals.Count < quantity)
        {
            GameObject clone = Instantiate(
                visualRoot.gameObject,
                transform,
                false
            );

            clone.name = $"StackVisual_{visuals.Count + 1}";

            foreach (Collider collider in
                clone.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false;
            }

            visuals.Add(clone.transform);
        }

        // Center the group on the original pickup.

        int columns = Mathf.CeilToInt(
            Mathf.Sqrt(quantity)
        );

        int rows = Mathf.CeilToInt(
            quantity / (float)columns
        );

        for (int i = 0; i < quantity; i++)
        {
            int row = i / columns;
            int column = i % columns;

            int itemsInRow = Mathf.Min(
                columns,
                quantity - row * columns
            );

            float offsetX =
                (column - (itemsInRow - 1) * 0.5f)
                * spacing;

            float offsetZ =
                (row - (rows - 1) * 0.5f)
                * spacing;

            Transform visual = visuals[i];

            visual.localPosition =
                originalPosition +
                new Vector3(offsetX, 0f, offsetZ);

            visual.localRotation =
                originalRotation *
                Quaternion.Euler(
                    0f,
                    i * 37f,
                    0f
                );

            visual.localScale = originalScale;
        }

        displayedQuantity = quantity;
    }
}