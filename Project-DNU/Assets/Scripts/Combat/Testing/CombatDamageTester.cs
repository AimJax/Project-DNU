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

    private string lastResult = "No hit recorded.";

    private void Update()
    {
        if (Keyboard.current == null)
            return;

        NetworkManager manager = NetworkManager.Singleton;

        if (manager != null &&
            manager.IsListening &&
            !manager.IsServer)
        {
            return;
        }

        if (Keyboard.current.f6Key.wasPressedThisFrame)
            TestDamage();

        if (Keyboard.current.f7Key.wasPressedThisFrame)
            RestoreHealth();
    }

    private void TestDamage()
    {
        Camera activeCamera = Camera.main;

        if (activeCamera == null)
        {
            Report("No active Main Camera found.");
            return;
        }

        Ray ray = activeCamera.ViewportPointToRay(
            new Vector3(0.5f, 0.5f, 0f));

        Physics.SyncTransforms();

        if (!Physics.Raycast(
            ray,
            out RaycastHit hit,
            testRange,
            hurtboxMask,
            QueryTriggerInteraction.Collide))
        {
            Report("Miss: no anatomical hurtbox detected.");
            return;
        }

        CombatHurtbox hurtbox =
            hit.collider.GetComponent<CombatHurtbox>();

        if (hurtbox == null)
        {
            Report("Collider has no CombatHurtbox component.");
            return;
        }

        CombatHealth health =
            hurtbox.CharacterRoot != null
                ? hurtbox.CharacterRoot.GetComponent<CombatHealth>()
                : null;

        if (health == null)
        {
            Report("Target has no CombatHealth component.");
            return;
        }

        float previousHealth = health.CurrentHealth;

        bool success = CombatDamageResolver.TryResolveHit(
            hurtbox,
            null,
            testDamage,
            out float appliedDamage);

        if (!success)
        {
            Report(
                $"Hit rejected: {hurtbox.BodyRegion}");
            return;
        }

        Report(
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
            FindObjectsByType<CombatHealth>(
                FindObjectsSortMode.None);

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
        float centerX = Screen.width * 0.5f;
        float centerY = Screen.height * 0.5f;

        GUI.DrawTexture(
            new Rect(centerX - 6f, centerY - 1f, 12f, 2f),
            Texture2D.whiteTexture);

        GUI.DrawTexture(
            new Rect(centerX - 1f, centerY - 6f, 2f, 12f),
            Texture2D.whiteTexture);

        GUILayout.BeginArea(
            new Rect(15f, 15f, 360f, 240f),
            GUI.skin.box);

        GUILayout.Label("DNU - COMBAT DIAGNOSTICS");
        GUILayout.Space(8f);

        GUILayout.Label("F6 - Apply test damage");
        GUILayout.Label("F7 - Restore health / revive");

        GUILayout.Space(8f);
        GUILayout.Label(lastResult);

        GUILayout.EndArea();
    }
}