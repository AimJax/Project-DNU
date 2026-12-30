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
    public string Classification => "One-handed sword";
    public string Profile => "Shortsword";
}
