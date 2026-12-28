using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

[DisallowMultipleComponent]
public sealed class CombatDamageTester : MonoBehaviour
{
    [Header("Testing Configuration")]
    [SerializeField, Min(1f)]
    private float testDamage = 25f;

    [SerializeField, Min(1f)]
    private float testRange = 30f;

    [SerializeField]
    private LayerMask hurtboxMask;

    [SerializeField] private Camera diagnosticCamera;
    private readonly RaycastHit[] hitBuffer = new RaycastHit[128];
    private bool targetingMode;
    private CursorLockMode previousLockMode;
    private bool previousCursorVisibility;

    private string lastResult = "No hit recorded.";
    private string hoveredTarget = "None";
    private string hoveredRegion = "None";

    private void Update()
    {
        if (!Application.isEditor && !Debug.isDebugBuild)
        {
            enabled = false;
            return;
        }

        if (Keyboard.current == null)
            return;

        NetworkManager manager = NetworkManager.Singleton;

        if (manager != null &&
            manager.IsListening &&
            !manager.IsServer)
        {
            ExitTargetingMode();
            return;
        }

        if (Keyboard.current.f5Key.wasPressedThisFrame)
        {
            if (targetingMode)
                ExitTargetingMode();
            else
                EnterTargetingMode();
        }

        if (targetingMode)
        {
            UpdateTargetPreview();

            if (Keyboard.current.f6Key.wasPressedThisFrame)
            {
                TestDamage();
            }
        }
        else if (Keyboard.current.f6Key.wasPressedThisFrame)
        {
            TestDamage();
        }

        if (Keyboard.current.f7Key.wasPressedThisFrame)
            RestoreHealth();
    }

    private void LateUpdate()
    {
        if (!targetingMode)
            return;

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void EnterTargetingMode()
    {
        previousLockMode = Cursor.lockState;
        previousCursorVisibility = Cursor.visible;

        targetingMode = true;

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    private void ExitTargetingMode()
    {
        if (!targetingMode)
            return;

        targetingMode = false;

        Cursor.lockState = previousLockMode;
        Cursor.visible = previousCursorVisibility;

        hoveredTarget = "None";
        hoveredRegion = "None";
    }

    private void OnDisable()
    {
        ExitTargetingMode();
    }

    private Transform FindLocalPlayer(Camera activeCamera)
    {
        NetworkManager manager = NetworkManager.Singleton;

        if (manager != null &&
            manager.IsListening &&
            manager.LocalClient != null &&
            manager.LocalClient.PlayerObject != null)
        {
            return manager.LocalClient.PlayerObject.transform;
        }

        if (activeCamera != null)
        {
            CombatHealth cameraOwner =
                activeCamera.GetComponentInParent<CombatHealth>();

            if (cameraOwner != null)
                return cameraOwner.transform;
        }

        return null;
    }

    private bool TryFindTarget(
        out CombatHurtbox hurtbox,
        out Transform attackerRoot,
        out Ray ray,
        out RaycastHit selectedHit)
    {
        hurtbox = null;
        attackerRoot = null;
        ray = default;
        selectedHit = default;

        Camera activeCamera = diagnosticCamera != null ? diagnosticCamera : Camera.main;

        if (activeCamera == null)
            return false;

        attackerRoot = FindLocalPlayer(activeCamera);

        if (attackerRoot == null)
            return false;

        if (targetingMode && Mouse.current != null)
        {
            ray = activeCamera.ScreenPointToRay(
                Mouse.current.position.ReadValue());
        }
        else
        {
            ray = activeCamera.ViewportPointToRay(
                new Vector3(0.5f, 0.5f, 0f));
        }

        Physics.SyncTransforms();

        int count = Physics.RaycastNonAlloc(ray, hitBuffer, testRange,
            hurtboxMask, QueryTriggerInteraction.Collide);
        // A full buffer may omit nearer hits; preserve correctness on overflow.
        RaycastHit[] hits = hitBuffer;
        if (count == hitBuffer.Length)
        {
            hits = Physics.RaycastAll(ray, testRange, hurtboxMask,
                QueryTriggerInteraction.Collide);
            count = hits.Length;
        }

        float nearest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.distance >= nearest)
                continue;
            CombatHurtbox candidate =
                hit.collider.GetComponent<CombatHurtbox>();

            if (candidate == null ||
                !candidate.isActiveAndEnabled ||
                candidate.CharacterRoot == null)
            {
                continue;
            }

            Transform targetRoot = candidate.CharacterRoot;

            if (targetRoot == attackerRoot ||
                targetRoot.IsChildOf(attackerRoot) ||
                attackerRoot.IsChildOf(targetRoot))
            {
                continue;
            }

            hurtbox = candidate;
            selectedHit = hit;
            nearest = hit.distance;
        }

        return hurtbox != null;
    }

    private void UpdateTargetPreview()
    {
        if (TryFindTarget(
            out CombatHurtbox hurtbox,
            out _,
            out Ray ray,
            out RaycastHit hit))
        {
            hoveredTarget = hurtbox.CharacterRoot.name;
            hoveredRegion = hurtbox.BodyRegion.ToString();

            Debug.DrawLine(
                ray.origin,
                hit.point,
                Color.green);
        }
        else
        {
            hoveredTarget = "None";
            hoveredRegion = "None";
        }
    }

    private void TestDamage()
    {
        if (!TryFindTarget(
            out CombatHurtbox hurtbox,
            out Transform attackerRoot,
            out Ray ray,
            out RaycastHit hit))
        {
            if (attackerRoot == null)
            {
                Report("Local player or camera not found.");
                return;
            }

            Debug.DrawRay(
                ray.origin,
                ray.direction * testRange,
                Color.red,
                2f);

            Report("Miss: no valid target detected.");
            return;
        }

        CombatHealth health =
            hurtbox.CharacterRoot.GetComponent<CombatHealth>();

        if (health == null)
        {
            Report("Target has no CombatHealth component.");
            return;
        }

        float previousHealth = health.CurrentHealth;

        bool success = CombatDamageResolver.TryResolveHit(
            hurtbox,
            attackerRoot,
            testDamage,
            out float appliedDamage);

        Debug.DrawLine(
            ray.origin,
            hit.point,
            success ? Color.green : Color.yellow,
            2f);

        if (!success)
        {
            Report(
                $"Target: {hurtbox.CharacterRoot.name}\n" +
                $"Hit rejected: {hurtbox.BodyRegion}\n" +
                $"Health: {health.CurrentHealth:F2}\n" +
                $"Dead: {health.IsDead}");

            return;
        }

        Report(
            $"Target: {hurtbox.CharacterRoot.name}\n" +
            $"Region: {hurtbox.BodyRegion}\n" +
            $"Base Damage: {testDamage:F2}\n" +
            $"Multiplier: {hurtbox.DamageMultiplier:F2}x\n" +
            $"Applied Damage: {appliedDamage:F2}\n" +
            $"Health: {previousHealth:F2} -> " +
            $"{health.CurrentHealth:F2}\n" +
            $"Dead: {health.IsDead}");
    }

    private void RestoreHealth()
    {
        CombatHealth[] targets =
            FindObjectsByType<CombatHealth>();

        int restored = 0;

        foreach (CombatHealth target in targets)
        {
            bool success = target.IsDead
                ? target.TryRevive()
                : target.TryRestoreFullHealth();

            if (success)
                restored++;
        }

        Report($"Health restored: {restored} target(s).");
    }

    private void Report(string message)
    {
        lastResult = message;

        Debug.Log(
            $"[Combat Test] {message}",
            this);
    }

    private void OnGUI()
    {
        if (!Application.isEditor && !Debug.isDebugBuild)
            return;

        if (!targetingMode)
        {
            float centerX = Screen.width * 0.5f;
            float centerY = Screen.height * 0.5f;

            GUI.DrawTexture(
                new Rect(centerX - 6f, centerY - 1f, 12f, 2f),
                Texture2D.whiteTexture);

            GUI.DrawTexture(
                new Rect(centerX - 1f, centerY - 6f, 2f, 12f),
                Texture2D.whiteTexture);
        }

        GUILayout.BeginArea(
            new Rect(15f, 15f, 390f, 330f),
            GUI.skin.box);

        GUILayout.Label("DNU - COMBAT DIAGNOSTICS");
        GUILayout.Space(8f);

        GUILayout.Label("F5 - Toggle precise targeting");

        GUILayout.Label("F6 - Apply test damage");

        GUILayout.Label("F7 - Restore health / revive");

        GUILayout.Space(8f);

        GUILayout.Label(
            targetingMode
                ? "Mode: Mouse targeting"
                : "Mode: Center crosshair");

        if (targetingMode)
        {
            GUILayout.Label($"Hover target: {hoveredTarget}");
            GUILayout.Label($"Hover region: {hoveredRegion}");
        }

        GUILayout.Space(8f);
        GUILayout.Label(lastResult);

        GUILayout.EndArea();
    }
}