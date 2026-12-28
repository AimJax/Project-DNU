using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

public static class CombatHurtboxGenerator
{
    private const string HurtboxLayer = "Hurtbox";
    private const string ObjectPrefix = "HB_";
    private const float Padding = 0.005f;
    private const float MinimumSize = 0.025f;

    private sealed class RegionDefinition
    {
        public HumanBodyBones Bone;
        public CombatBodyRegion Region;
        public float Multiplier;
        public bool UseCapsule;

        public RegionDefinition(
            HumanBodyBones bone,
            CombatBodyRegion region,
            float multiplier,
            bool useCapsule)
        {
            Bone = bone;
            Region = region;
            Multiplier = multiplier;
            UseCapsule = useCapsule;
        }
    }

    private sealed class RegionFit
    {
        public RegionDefinition Definition;
        public Transform Bone;
        public readonly List<Vector3> Points = new();
    }

    private static RegionDefinition[] CreateDefinitions() => new RegionDefinition[]
    {
        new(HumanBodyBones.Head,
            CombatBodyRegion.Head, 2f, true),

        new(HumanBodyBones.Neck,
            CombatBodyRegion.Neck, 1.5f, true),

        new(HumanBodyBones.Chest,
            CombatBodyRegion.Chest, 1f, false),

        new(HumanBodyBones.Spine,
            CombatBodyRegion.Abdomen, 1.15f, false),

        new(HumanBodyBones.Hips,
            CombatBodyRegion.Pelvis, 1f, false),

        new(HumanBodyBones.LeftUpperArm,
            CombatBodyRegion.LeftUpperArm, 0.75f, true),

        new(HumanBodyBones.LeftLowerArm,
            CombatBodyRegion.LeftForearm, 0.75f, true),

        new(HumanBodyBones.LeftHand,
            CombatBodyRegion.LeftHand, 0.6f, false),

        new(HumanBodyBones.RightUpperArm,
            CombatBodyRegion.RightUpperArm, 0.75f, true),

        new(HumanBodyBones.RightLowerArm,
            CombatBodyRegion.RightForearm, 0.75f, true),

        new(HumanBodyBones.RightHand,
            CombatBodyRegion.RightHand, 0.6f, false),

        new(HumanBodyBones.LeftUpperLeg,
            CombatBodyRegion.LeftThigh, 0.85f, true),

        new(HumanBodyBones.LeftLowerLeg,
            CombatBodyRegion.LeftCalf, 0.85f, true),

        new(HumanBodyBones.LeftFoot,
            CombatBodyRegion.LeftFoot, 0.6f, false),

        new(HumanBodyBones.RightUpperLeg,
            CombatBodyRegion.RightThigh, 0.85f, true),

        new(HumanBodyBones.RightLowerLeg,
            CombatBodyRegion.RightCalf, 0.85f, true),

        new(HumanBodyBones.RightFoot,
            CombatBodyRegion.RightFoot, 0.6f, false)
    };

    [MenuItem("DNU/Combat/Generate Anatomical Hurtboxes")]
    private static void GenerateHurtboxes()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError(
                "Exit Play Mode before generating hurtboxes.");
            return;
        }

        int layer = LayerMask.NameToLayer(HurtboxLayer);

        if (layer < 0)
        {
            Debug.LogError(
                "Create the Hurtbox layer first.");
            return;
        }

        var stage = PrefabStageUtility.GetCurrentPrefabStage();

        if (stage == null)
        {
            Debug.LogError(
                "Open PF_Player in Prefab Mode first.");
            return;
        }

        GameObject root = stage.prefabContentsRoot;

        if (root.name != "PF_Player")
        {
            Debug.LogError(
                "This generator currently targets PF_Player.");
            return;
        }

        if (root.GetComponentsInChildren<CombatHurtbox>(true)
            .Length > 0)
        {
            Debug.LogError(
                "Existing hurtboxes detected. " +
                "Generation cancelled to prevent duplicates.");
            return;
        }

        Animator animator =
            root.GetComponentInChildren<Animator>(true);

        if (animator == null ||
            animator.avatar == null ||
            !animator.avatar.isValid ||
            !animator.isHuman)
        {
            Debug.LogError(
                "A valid Humanoid Animator is required.");
            return;
        }

        SkinnedMeshRenderer body = FindBodyRenderer(root);

        if (body == null || body.sharedMesh == null)
        {
            Debug.LogError(
                "Could not find the Body skinned mesh.");
            return;
        }

        List<RegionFit> fits = new();

        Dictionary<Transform, RegionFit> boneMap = new();

        foreach (RegionDefinition definition in CreateDefinitions())
        {
            Transform bone =
                animator.GetBoneTransform(definition.Bone);

            if (bone == null)
            {
                Debug.LogError(
                    $"Missing humanoid bone: {definition.Bone}");
                return;
            }

            RegionFit fit = new RegionFit
            {
                Definition = definition,
                Bone = bone
            };

            fits.Add(fit);
            boneMap.Add(bone, fit);
        }

        if (!CollectMeshPoints(body, boneMap))
            return;

        foreach (RegionFit fit in fits)
        {
            if (fit.Points.Count < 3)
            {
                Debug.LogError(
                    $"Insufficient mesh vertices for " +
                    $"{fit.Definition.Region}. " +
                    "No hurtboxes were created.");

                return;
            }
        }

        Undo.IncrementCurrentGroup();

        int undoGroup = Undo.GetCurrentGroup();

        Undo.SetCurrentGroupName(
            "Generate Anatomical Hurtboxes");

        try
        {
            foreach (RegionFit fit in fits)
            {
                CreateHurtbox(
                    fit,
                    root.transform,
                    layer);
            }

            EditorSceneManager.MarkSceneDirty(root.scene);

            Undo.CollapseUndoOperations(undoGroup);

            Selection.activeGameObject = root;

            Debug.Log(
                $"Successfully generated {fits.Count} " +
                "anatomical hurtboxes on PF_Player.",
                root);
        }
        catch (System.Exception exception)
        {
            Undo.RevertAllDownToGroup(undoGroup);

            Debug.LogException(exception);
        }
    }

    private static SkinnedMeshRenderer FindBodyRenderer(
        GameObject root)
    {
        var renderers =
            root.GetComponentsInChildren<SkinnedMeshRenderer>(
                true);

        foreach (var renderer in renderers)
        {
            if (renderer.gameObject.name == "Body")
                return renderer;
        }

        return null;
    }

    private static bool CollectMeshPoints(
        SkinnedMeshRenderer body,
        Dictionary<Transform, RegionFit> boneMap)
    {
        Mesh mesh = body.sharedMesh;

        try
        {
            Vector3[] vertices = mesh.vertices;
            BoneWeight[] weights = mesh.boneWeights;
            Matrix4x4[] bindPoses = mesh.bindposes;
            Transform[] bones = body.bones;

            if (vertices.Length == 0 ||
                weights.Length != vertices.Length ||
                bindPoses.Length != bones.Length)
            {
                Debug.LogError(
                    "Invalid mesh skinning data.");
                return false;
            }

            for (int i = 0; i < vertices.Length; i++)
            {
                BoneWeight weight = weights[i];

                int index = GetDominantBoneIndex(weight);

                if (index < 0 || index >= bones.Length)
                    continue;

                Transform sourceBone = bones[index];

                if (sourceBone == null)
                    continue;

                Transform mappedBone = sourceBone;

                RegionFit fit = null;

                while (mappedBone != null)
                {
                    if (boneMap.TryGetValue(
                        mappedBone, out fit))
                    {
                        break;
                    }

                    mappedBone = mappedBone.parent;
                }

                if (fit == null)
                    continue;

                Vector3 localPoint =
                    bindPoses[index].MultiplyPoint3x4(
                        vertices[i]);

                if (sourceBone != fit.Bone)
                {
                    Vector3 worldPoint =
                        sourceBone.TransformPoint(localPoint);

                    localPoint =
                        fit.Bone.InverseTransformPoint(
                            worldPoint);
                }

                fit.Points.Add(localPoint);
            }

            return true;
        }
        catch (System.Exception exception)
        {
            Debug.LogError(
                "Unable to read Body mesh skinning data. " +
                "Check the model's Read/Write settings.");

            Debug.LogException(exception);

            return false;
        }
    }

    private static int GetDominantBoneIndex(
        BoneWeight weight)
    {
        int index = weight.boneIndex0;
        float highest = weight.weight0;

        if (weight.weight1 > highest)
        {
            index = weight.boneIndex1;
            highest = weight.weight1;
        }

        if (weight.weight2 > highest)
        {
            index = weight.boneIndex2;
            highest = weight.weight2;
        }

        if (weight.weight3 > highest)
        {
            index = weight.boneIndex3;
            highest = weight.weight3;
        }

        return highest > 0f ? index : -1;
    }

    private static Bounds CalculateBounds(
        List<Vector3> points)
    {
        Bounds bounds =
            new Bounds(points[0], Vector3.zero);

        for (int i = 1; i < points.Count; i++)
            bounds.Encapsulate(points[i]);

        bounds.Expand(Padding * 2f);

        Vector3 size = bounds.size;

        size.x = Mathf.Max(size.x, MinimumSize);
        size.y = Mathf.Max(size.y, MinimumSize);
        size.z = Mathf.Max(size.z, MinimumSize);

        bounds.size = size;

        return bounds;
    }

    private static void CreateHurtbox(
        RegionFit fit,
        Transform characterRoot,
        int layer)
    {
        Bounds bounds = CalculateBounds(fit.Points);

        GameObject hurtbox = new GameObject(
            ObjectPrefix + fit.Definition.Region);

        Undo.RegisterCreatedObjectUndo(
            hurtbox,
            "Create Anatomical Hurtbox");

        Undo.SetTransformParent(
            hurtbox.transform,
            fit.Bone,
            "Attach Hurtbox to Bone");

        hurtbox.transform.localPosition = bounds.center;
        hurtbox.transform.localRotation = Quaternion.identity;
        hurtbox.transform.localScale = Vector3.one;

        hurtbox.layer = layer;

        Collider collider;

        if (fit.Definition.UseCapsule)
        {
            CapsuleCollider capsule =
                Undo.AddComponent<CapsuleCollider>(hurtbox);

            ConfigureCapsule(
                capsule,
                bounds,
                fit.Points);

            collider = capsule;
        }
        else
        {
            BoxCollider box =
                Undo.AddComponent<BoxCollider>(hurtbox);

            box.center = Vector3.zero;
            box.size = bounds.size;

            collider = box;
        }

        collider.isTrigger = true;

        CombatHurtbox component =
            Undo.AddComponent<CombatHurtbox>(hurtbox);

        component.Configure(
            fit.Definition.Region,
            fit.Definition.Multiplier,
            characterRoot);

        EditorUtility.SetDirty(component);
        EditorUtility.SetDirty(collider);
    }

    private static void ConfigureCapsule(
        CapsuleCollider capsule,
        Bounds bounds,
        List<Vector3> points)
    {
        Vector3 size = bounds.size;

        int axis = 0;

        if (size.y > size[axis])
            axis = 1;

        if (size.z > size[axis])
            axis = 2;

        int radialAxisA = (axis + 1) % 3;
        int radialAxisB = (axis + 2) % 3;

        float radius = MinimumSize * 0.5f;

        foreach (Vector3 point in points)
        {
            Vector3 offset = point - bounds.center;

            float a = offset[radialAxisA];
            float b = offset[radialAxisB];

            float radialDistance =
                Mathf.Sqrt(a * a + b * b);

            radius = Mathf.Max(
                radius,
                radialDistance + Padding);
        }

        capsule.center = Vector3.zero;
        capsule.direction = axis;
        capsule.radius = radius;

        capsule.height = Mathf.Max(
            size[axis],
            radius * 2f);
    }
}