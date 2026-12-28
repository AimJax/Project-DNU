using UnityEngine;

public enum CombatBodyRegion
{
    Head,
    Neck,
    Chest,
    Abdomen,
    Pelvis,

    LeftUpperArm,
    LeftForearm,
    LeftHand,

    RightUpperArm,
    RightForearm,
    RightHand,

    LeftThigh,
    LeftCalf,
    LeftFoot,

    RightThigh,
    RightCalf,
    RightFoot
}

[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public sealed class CombatHurtbox : MonoBehaviour
{
    [Header("Anatomical Region")]
    [SerializeField]
    private CombatBodyRegion bodyRegion;

    [Header("Combat Properties")]
    [SerializeField, Min(0f)]
    private float damageMultiplier = 1f;

    [Header("References")]
    [SerializeField]
    private Transform characterRoot;

    private Collider hurtboxCollider;

    public CombatBodyRegion BodyRegion => bodyRegion;

    public float DamageMultiplier => damageMultiplier;

    public Transform CharacterRoot => characterRoot;

    public Collider HurtboxCollider
    {
        get
        {
            if (hurtboxCollider == null)
                hurtboxCollider = GetComponent<Collider>();

            return hurtboxCollider;
        }
    }

    private void Awake()
    {
        hurtboxCollider = GetComponent<Collider>();
    }

    public void Configure(
        CombatBodyRegion region,
        float multiplier,
        Transform ownerRoot)
    {
        bodyRegion = region;
        damageMultiplier = Mathf.Max(0f, multiplier);
        characterRoot = ownerRoot;

        HurtboxCollider.isTrigger = true;
    }

    public void SetHurtboxEnabled(bool value)
    {
        HurtboxCollider.enabled = value;
    }

    public float CalculateRegionalDamage(float baseDamage)
    {
        return Mathf.Max(0f, baseDamage) * damageMultiplier;
    }
}