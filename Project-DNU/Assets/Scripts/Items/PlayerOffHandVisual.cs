using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerEquipment))]
public class PlayerOffHandVisual : MonoBehaviour
{
    [Header("Shield Attachment")]
    [SerializeField]
    private Vector3 localPosition =
        new Vector3(0f, 0.09f, 0f);

    [SerializeField]
    private Vector3 localRotation = Vector3.zero;

    [SerializeField]
    private Vector3 localScale = Vector3.one;

    private PlayerEquipment equipment;
    private Animator animator;
    private Transform leftHand;

    private ItemData currentItem;
    private GameObject currentVisual;

    private void Awake()
    {
        equipment = GetComponent<PlayerEquipment>();
        animator = GetComponentInChildren<Animator>(true);

        if (animator != null &&
            animator.avatar != null &&
            animator.avatar.isValid &&
            animator.isHuman)
        {
            leftHand = animator.GetBoneTransform(
                HumanBodyBones.LeftHand
            );
        }

        if (leftHand == null)
        {
            Debug.LogWarning(
                "[DNU Equipment Visual] Left Hand bone not found.",
                this
            );
        }
    }

    private void LateUpdate()
    {
        if (equipment == null || leftHand == null)
            return;

        ItemData equippedItem =
            equipment.IsOffHandLocked()
                ? null
                : equipment.GetEquippedItem(
                    EquipmentSlot.OffHand
                );

        if (equippedItem != currentItem)
        {
            RemoveVisual();
            currentItem = equippedItem;

            if (currentItem != null)
                CreateVisual(currentItem);
        }

        if (currentVisual != null)
        {
            Transform visualTransform =
                currentVisual.transform;

            visualTransform.localPosition =
                localPosition;

            visualTransform.localRotation =
                Quaternion.Euler(localRotation);

            visualTransform.localScale =
                localScale;
        }
    }

    private void CreateVisual(ItemData item)
    {
        GameObject prefab = item.equippedPrefab;

        if (prefab == null)
            return;

        MeshFilter sourceMesh =
            prefab.GetComponent<MeshFilter>();

        MeshRenderer sourceRenderer =
            prefab.GetComponent<MeshRenderer>();

        if (sourceMesh == null ||
            sourceMesh.sharedMesh == null ||
            sourceRenderer == null)
        {
            Debug.LogWarning(
                "[DNU Equipment Visual] Invalid visual prefab.",
                this
            );

            return;
        }

        currentVisual =
            new GameObject(item.itemName + "_Equipped");

        currentVisual.layer = prefab.layer;

        currentVisual.transform.SetParent(
            leftHand,
            false
        );

        MeshFilter visualMesh =
            currentVisual.AddComponent<MeshFilter>();

        visualMesh.sharedMesh =
            sourceMesh.sharedMesh;

        MeshRenderer visualRenderer =
            currentVisual.AddComponent<MeshRenderer>();

        visualRenderer.sharedMaterials =
            sourceRenderer.sharedMaterials;

        visualRenderer.shadowCastingMode =
            sourceRenderer.shadowCastingMode;

        visualRenderer.receiveShadows =
            sourceRenderer.receiveShadows;

        Debug.Log(
            $"[DNU Equipment Visual] Showing {item.itemName}",
            this
        );
    }

    private void RemoveVisual()
    {
        if (currentVisual != null)
        {
            currentVisual.SetActive(false);
            Destroy(currentVisual);
        }

        currentVisual = null;
        currentItem = null;
    }

    private void OnDisable()
    {
        RemoveVisual();
    }
}