using UnityEngine;
using Unity.Netcode;

public enum CombatDefenseResult : byte { None, Block, Parry, Dodge }

public static class CombatDamageResolver
{
    public static bool TryResolveHit(CombatHurtbox hurtbox, Transform attackerRoot,
        float baseDamage, out float appliedDamage) =>
        ResolveHit(hurtbox, attackerRoot, baseDamage, false, out appliedDamage, out _);

    public static bool TryResolveMeleeHit(CombatHurtbox hurtbox, Transform attackerRoot,
        float baseDamage, out float appliedDamage, out CombatDefenseResult defense) =>
        ResolveHit(hurtbox, attackerRoot, baseDamage, true, out appliedDamage, out defense);

    private static bool ResolveHit(CombatHurtbox hurtbox, Transform attackerRoot,
        float baseDamage, bool melee, out float appliedDamage, out CombatDefenseResult defense)
    {
        appliedDamage = 0f;
        defense = CombatDefenseResult.None;
        if (hurtbox == null || !hurtbox.isActiveAndEnabled ||
            hurtbox.HurtboxCollider == null || !hurtbox.HurtboxCollider.enabled) return false;
        if (float.IsNaN(baseDamage) || float.IsInfinity(baseDamage) || baseDamage <= 0f) return false;
        Transform targetRoot = hurtbox.CharacterRoot;
        if (targetRoot == null) return false;
        if (attackerRoot != null &&
            (attackerRoot == targetRoot || attackerRoot.IsChildOf(targetRoot))) return false;
        CombatHealth targetHealth = targetRoot.GetComponent<CombatHealth>();
        if (targetHealth == null || targetHealth.IsDead) return false;
        NetworkManager manager = NetworkManager.Singleton;
        if (manager != null && manager.IsListening && !manager.IsServer) return false;
        float regionalDamage = hurtbox.CalculateRegionalDamage(baseDamage);
        if (float.IsNaN(regionalDamage) || float.IsInfinity(regionalDamage) ||
            regionalDamage <= 0f) return false;

        if (melee)
        {
            PlayerCombat defender = targetRoot.GetComponent<PlayerCombat>();
            if (defender != null)
            {
                defense = defender.ResolveIncomingMelee(attackerRoot, baseDamage);
                if (defense == CombatDefenseResult.Parry || defense == CombatDefenseResult.Dodge) return true;
                if (defense == CombatDefenseResult.Block)
                {
                    regionalDamage *= defender.BlockDamageMultiplier;
                    if (regionalDamage <= 0.00001f) return true;
                }
            }
        }
        float previousHealth = targetHealth.CurrentHealth;
        if (!targetHealth.TryApplyDamage(regionalDamage)) return false;
        appliedDamage = previousHealth - targetHealth.CurrentHealth;
        return appliedDamage > 0f;
    }
}
