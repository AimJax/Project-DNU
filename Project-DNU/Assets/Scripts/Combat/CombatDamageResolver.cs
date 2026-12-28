using UnityEngine;
using Unity.Netcode;

public static class CombatDamageResolver
{
    public static bool TryResolveHit(
        CombatHurtbox hurtbox,
        Transform attackerRoot,
        float baseDamage,
        out float appliedDamage)
    {
        appliedDamage = 0f;

        if (hurtbox == null ||
            !hurtbox.isActiveAndEnabled ||
            !hurtbox.HurtboxCollider.enabled)
        {
            return false;
        }

        if (float.IsNaN(baseDamage) ||
            float.IsInfinity(baseDamage) ||
            baseDamage <= 0f)
        {
            return false;
        }

        Transform targetRoot = hurtbox.CharacterRoot;

        if (targetRoot == null)
            return false;

        // Prevent self-inflicted weapon damage.
        if (attackerRoot != null &&
            (attackerRoot == targetRoot ||
             attackerRoot.IsChildOf(targetRoot)))
        {
            return false;
        }

        CombatHealth targetHealth =
            targetRoot.GetComponent<CombatHealth>();

        if (targetHealth == null || targetHealth.IsDead)
            return false;

        // Only the server may resolve online damage.
        NetworkManager manager = NetworkManager.Singleton;

        if (manager != null &&
            manager.IsListening &&
            !manager.IsServer)
        {
            return false;
        }

        float regionalDamage =
            hurtbox.CalculateRegionalDamage(baseDamage);

        if (float.IsNaN(regionalDamage) ||
            float.IsInfinity(regionalDamage) ||
            regionalDamage <= 0f)
        {
            return false;
        }

        float previousHealth = targetHealth.CurrentHealth;

        if (!targetHealth.TryApplyDamage(regionalDamage))
            return false;

        appliedDamage =
            previousHealth - targetHealth.CurrentHealth;

        return appliedDamage > 0f;
    }
}