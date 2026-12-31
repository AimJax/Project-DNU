using UnityEngine;

// Stable IDs, independent of Resources enumeration order. Zero is the authored player equipment.
[CreateAssetMenu(menuName = "DNU/One-handed sword")]
public sealed class SwordDefinition : ScriptableObject
{
    public ushort id;
    public string displayName;
    public GameObject visual;
    public Vector3 handOffset, handEuler, seatOffset, seatEuler;
    public float radius = .025f;
    [Header("Combat balance (1 = approved shortsword baseline)")]
    [Range(0.5f, 2f)] public float lightDamageMultiplier = 1f;
    [Range(0.5f, 2f)] public float heavyDamageMultiplier = 1f;
    [Range(0.5f, 2f)] public float attackSpeedMultiplier = 1f;
    [Range(0.5f, 2f)] public float recoveryDurationMultiplier = 1f;
    [Range(0.5f, 2f)] public float attackStaminaMultiplier = 1f;
    [Range(0.5f, 2f)] public float postureDamageMultiplier = 1f;
    [Range(0.5f, 2f)] public float lightHitstopMultiplier = 1f;
    [Range(0.5f, 2f)] public float heavyHitstopMultiplier = 1f;
    [Range(0.5f, 2f)] public float cameraImpactMultiplier = 1f;
    [Range(0.5f, 2f)] public float riposteDamageMultiplier = 1f;
    [Header("Paired presentation (base layer)")]
    public string riposteAttacker = "Riposte", riposteVictim = "RiposteVictim";
    [Min(.1f)] public float pairDistance = 1.24f;
    public string Classification => "One-handed sword";
    public string Profile => "Shortsword";
}
