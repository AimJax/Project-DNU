using UnityEngine;
using Unity.Netcode;

public enum CombatDefenseResult : byte { None, Block, Parry, Dodge }

public static class CombatDamageResolver
{
    // Pressure uses the attack's configured base damage, not body multipliers.
    private const float HitPressureScale = 1.25f;
    private const float BlockPressureScale = 1.5f;
    private const float ParryPressureScale = 1.5f;

    public static bool TryResolveHit(CombatHurtbox hurtbox, Transform attackerRoot,
        float baseDamage, out float appliedDamage) =>
        ResolveHit(hurtbox, attackerRoot, baseDamage, false, out appliedDamage, out _);

    public static bool TryResolveMeleeHit(CombatHurtbox hurtbox, Transform attackerRoot,
        float baseDamage, out float appliedDamage, out CombatDefenseResult defense, bool historicalMiss = false, Vector3? contact = null, Vector3? incoming = null, float? postureBaseDamage = null) =>
        ResolveHit(hurtbox, attackerRoot, baseDamage, true, out appliedDamage, out defense, historicalMiss, contact, incoming, postureBaseDamage);

    private static bool ResolveHit(CombatHurtbox hurtbox, Transform attackerRoot,
        float baseDamage, bool melee, out float appliedDamage, out CombatDefenseResult defense, bool historicalMiss = false, Vector3? contact = null, Vector3? incoming = null, float? postureBaseDamage = null)
    {
        appliedDamage = 0f;
        defense = CombatDefenseResult.None;
        if (hurtbox == null || !hurtbox.isActiveAndEnabled ||
            hurtbox.HurtboxCollider == null || !hurtbox.HurtboxCollider.enabled) return false;
        if (float.IsNaN(baseDamage) || float.IsInfinity(baseDamage) || baseDamage <= 0f) return false;
        float postureDamage = postureBaseDamage ?? baseDamage;
        if (!float.IsFinite(postureDamage) || postureDamage <= 0f) return false;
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

        bool wasBroken = targetHealth.IsPostureBroken;
        if (melee)
        {
            CombatHealth attackerHealth = attackerRoot != null ? attackerRoot.GetComponent<CombatHealth>() : null;
            if (attackerHealth != null && (attackerHealth.IsDead || attackerHealth.IsPostureBroken)) return false;
            PlayerCombat defender = targetRoot.GetComponent<PlayerCombat>();
            if (defender != null && !historicalMiss)
            {
                defense = defender.ResolveIncomingMelee(attackerRoot, baseDamage,
                    contact ?? hurtbox.HurtboxCollider.bounds.center, incoming ?? (targetRoot.position - attackerRoot.position).normalized);
                if (defense == CombatDefenseResult.Dodge) return true;
                if (defense == CombatDefenseResult.Parry)
                {
                    if (attackerHealth != null) attackerHealth.AddPosturePressure(postureDamage * ParryPressureScale);
                    return true;
                }
                if (defense == CombatDefenseResult.Block)
                {
                    targetHealth.AddPosturePressure(postureDamage * BlockPressureScale);
                    regionalDamage *= defender.BlockDamageMultiplier;
                    if (regionalDamage <= 0.00001f)
                    {
                        targetHealth.RegisterDamageReaction(attackerRoot, baseDamage, wasBroken, true);
                        return true;
                    }
                }
            }
        }
        // The strike that breaks posture is not itself a vulnerability bonus.
        if (melee && wasBroken) regionalDamage *= targetHealth.PostureVulnerabilityMultiplier;
        float previousHealth = targetHealth.CurrentHealth;
        if (!targetHealth.TryApplyDamage(regionalDamage)) return false;
        // God mode reports would-be damage for the debug hit pipeline, without reducing HP.
        appliedDamage = targetHealth.DebugGodMode ? Mathf.Min(previousHealth, regionalDamage) : previousHealth - targetHealth.CurrentHealth;
        if (melee && appliedDamage > 0f && defense == CombatDefenseResult.None && !wasBroken)
            targetHealth.AddPosturePressure(postureDamage * HitPressureScale);
        if (appliedDamage > 0f)
            targetHealth.RegisterDamageReaction(attackerRoot, baseDamage, wasBroken, defense == CombatDefenseResult.Block);
        return appliedDamage > 0f;
    }
}
