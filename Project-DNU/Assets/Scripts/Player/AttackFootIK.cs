using UnityEngine;

// Lives on the Animator object so Unity delivers OnAnimatorIK.
// Presentation only: never moves the networked character or its collider.
[DisallowMultipleComponent]
public sealed class AttackFootIK : MonoBehaviour
{
    private Animator animator;
    private Transform root;
    private PlayerMovement movement;
    private readonly RaycastHit[] hits = new RaycastHit[32];
    private int phase = -1, capturedPhase = -1;
    private float progress, desiredWeight, weight;
    private bool leftLead, captured;
    private Vector3 origin, leftAnchor, rightAnchor;
    private Quaternion leftRotation, rightRotation;
    private float leftHeight, rightHeight;
    private float pelvisOffset;

    public void Initialize(Animator source, Transform playerRoot, PlayerMovement playerMovement)
    {
        animator = source;
        root = playerRoot;
        movement = playerMovement;
    }

    public void SetStep(int attackPhase, float stepProgress, float blend, bool leadLeft)
    {
        phase = attackPhase;
        progress = stepProgress;
        desiredWeight = blend;
        leftLead = leadLeft;
    }

    private bool Ground(Vector3 point, out RaycastHit best)
    {
        best = default;
        float nearest = float.PositiveInfinity;
        int count = Physics.RaycastNonAlloc(point + Vector3.up * 0.45f, Vector3.down,
            hits, 1.1f, movement.GroundMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.collider == null || hit.collider.transform.IsChildOf(root) ||
                Vector3.Dot(hit.normal, Vector3.up) < 0.65f || hit.distance >= nearest) continue;
            best = hit;
            nearest = hit.distance;
        }
        return nearest < float.PositiveInfinity;
    }

    private float FootHeight(Vector3 point)
    {
        return Ground(point, out RaycastHit hit) ? Mathf.Clamp(point.y - hit.point.y, 0.045f, 0.15f) : 0.08f;
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (layerIndex != 0 || animator == null || root == null || movement == null) return;
        float dt = Time.deltaTime;
        bool local = movement.enabled;
        float target = local && !movement.IsPhysicallyGrounded ? 0f : desiredWeight;
        Vector3 l = animator.GetIKPosition(AvatarIKGoal.LeftFoot);
        Vector3 r = animator.GetIKPosition(AvatarIKGoal.RightFoot);
        if (phase >= 0 && target > 0.001f && (!captured || capturedPhase != phase))
        {
            // Reuse the last solved contacts across rapid attack changes.
            leftAnchor = captured && weight > 0.01f ? leftAnchor : l;
            rightAnchor = captured && weight > 0.01f ? rightAnchor : r;
            leftRotation = animator.GetIKRotation(AvatarIKGoal.LeftFoot);
            rightRotation = animator.GetIKRotation(AvatarIKGoal.RightFoot);
            leftHeight = FootHeight(l);
            rightHeight = FootHeight(r);
            origin = root.position;
            captured = true;
            capturedPhase = phase;
        }
        weight = Mathf.MoveTowards(weight, target, dt / 0.10f);
        if (!captured || weight <= 0.001f)
        {
            captured = false;
            pelvisOffset = 0f;
            animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, 0f);
            animator.SetIKPositionWeight(AvatarIKGoal.RightFoot, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftFoot, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.RightFoot, 0f);
            return;
        }
        Vector3 travel = Vector3.ProjectOnPlane(root.position - origin, Vector3.up);
        travel = Vector3.ClampMagnitude(travel, 0.75f);
        // The lead foot advances first; the trailing foot catches up afterward.
        float lead = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.65f, progress));
        float trail = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1f, progress));
        float lp = leftLead ? lead : trail;
        float rp = leftLead ? trail : lead;
        Vector3 lt = leftAnchor + travel * lp;
        Vector3 rt = rightAnchor + travel * rp;
        float lift = Mathf.Min(0.12f, travel.magnitude * 0.35f);
        Quaternion lr = leftRotation, rr = rightRotation;
        Constrain(ref lt, ref lr, leftHeight, Mathf.Sin(lp * Mathf.PI) * lift);
        Constrain(ref rt, ref rr, rightHeight, Mathf.Sin(rp * Mathf.PI) * lift);
        float lower = Mathf.Clamp(Mathf.Min(lt.y - l.y, rt.y - r.y), -0.12f, 0f);
        pelvisOffset = Mathf.MoveTowards(pelvisOffset, lower * weight, dt * 0.8f);
        animator.bodyPosition += Vector3.up * pelvisOffset;
        Apply(AvatarIKGoal.LeftFoot, lt, lr);
        Apply(AvatarIKGoal.RightFoot, rt, rr);
    }

    private void Constrain(ref Vector3 point, ref Quaternion rotation, float height, float lift)
    {
        if (!Ground(point, out RaycastHit hit)) return;
        point.y = hit.point.y + height + lift;
        Vector3 up = rotation * Vector3.up;
        rotation = Quaternion.FromToRotation(up, hit.normal) * rotation;
    }

    private void Apply(AvatarIKGoal goal, Vector3 point, Quaternion rotation)
    {
        animator.SetIKPositionWeight(goal, weight);
        animator.SetIKRotationWeight(goal, weight * 0.65f);
        animator.SetIKPosition(goal, point);
        animator.SetIKRotation(goal, rotation);
    }
}
