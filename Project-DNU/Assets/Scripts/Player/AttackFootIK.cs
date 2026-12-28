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
    private float stepDistance, stepLift, engageTime = 0.10f;
    private Vector3 stepDirection, lastLeft, lastRight;
    private float allowedDistance;
    private Vector3 finalLeft, finalRight;
    private Quaternion finalLeftRotation, finalRightRotation;
    private bool hasTargets;
    private bool releasing;
    private Quaternion captureHeading;
    private Vector3 leftLanding, rightLanding;
    private Quaternion leftLandingRotation, rightLandingRotation;
    private bool leftLocked, rightLocked;
    private readonly RaycastHit[] obstacleHits = new RaycastHit[32];

    public void Initialize(Animator source, Transform playerRoot, PlayerMovement playerMovement)
    {
        animator = source;
        root = playerRoot;
        movement = playerMovement;
    }

    public void SetStep(int attackPhase, float stepProgress, float blend, bool leadLeft, float distance, float lift, float engage)
    {
        desiredWeight = blend;
        if (attackPhase < 0)
        {
            releasing = true;
            phase = -1;
            return;
        }
        bool newStep = phase != attackPhase;
        phase = attackPhase;
        if (newStep) progress = stepProgress;
        else progress = Mathf.Max(progress, stepProgress);
        releasing = false;
        leftLead = leadLeft;
        if (attackPhase >= 0)
        {
            stepDistance = distance;
            stepLift = lift;
            engageTime = engage;
        }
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
        if (phase >= 0 && target > 0.001f && (capturedPhase != phase || !captured))
        {
            // Reuse the last solved contacts across rapid attack changes.
            leftAnchor = captured && weight > 0.01f ? lastLeft : l;
            rightAnchor = captured && weight > 0.01f ? lastRight : r;
            leftRotation = animator.GetIKRotation(AvatarIKGoal.LeftFoot);
            rightRotation = animator.GetIKRotation(AvatarIKGoal.RightFoot);
            leftHeight = FootHeight(l);
            rightHeight = FootHeight(r);
            origin = root.position;
            captureHeading = root.rotation;
            leftLocked = rightLocked = false;
            stepDirection = Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
            allowedDistance = stepDistance;
            CharacterController controller = root.GetComponent<CharacterController>();
            if (controller != null)
            {
                Vector3 center = root.TransformPoint(controller.center);
                float radius = Mathf.Max(0.02f, controller.radius - controller.skinWidth);
                float half = Mathf.Max(0f, controller.height * 0.5f - controller.radius);
                int count = Physics.CapsuleCastNonAlloc(center + Vector3.up * half, center - Vector3.up * half,
                    radius, stepDirection, obstacleHits, stepDistance, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = obstacleHits[i];
                    if (hit.collider == null || hit.collider.transform.IsChildOf(root) ||
                        Vector3.Dot(hit.normal, Vector3.up) > 0.65f) continue;
                    allowedDistance = Mathf.Min(allowedDistance, Mathf.Max(0f, hit.distance - 0.02f));
                }
            }
            leftLanding = leftAnchor + stepDirection * allowedDistance;
            rightLanding = rightAnchor + stepDirection * allowedDistance;
            leftLandingRotation = leftRotation;
            rightLandingRotation = rightRotation;
            captured = true;
            capturedPhase = phase;
            hasTargets = false;
        }
        weight = Mathf.MoveTowards(weight, target, dt / (target > weight ? Mathf.Max(0.01f, engageTime) : 0.12f));
        if (!captured || weight <= 0.001f)
        {
            captured = false;
            hasTargets = false;
            if (phase < 0) capturedPhase = -1;
            pelvisOffset = 0f;
            animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, 0f);
            animator.SetIKPositionWeight(AvatarIKGoal.RightFoot, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftFoot, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.RightFoot, 0f);
            return;
        }
        // Freeze the last evaluated world-space targets throughout release.
        // Also hold them during the windup of a newly queued attack until capture.
        if (hasTargets && (releasing || capturedPhase != phase))
        {
            pelvisOffset = Mathf.MoveTowards(pelvisOffset, 0f, dt * 0.8f);
            animator.bodyPosition += Vector3.up * pelvisOffset;
            lastLeft = Vector3.Lerp(l, finalLeft, weight);
            lastRight = Vector3.Lerp(r, finalRight, weight);
            Apply(AvatarIKGoal.LeftFoot, finalLeft, finalLeftRotation);
            Apply(AvatarIKGoal.RightFoot, finalRight, finalRightRotation);
            return;
        }
        Vector3 travel = Vector3.ProjectOnPlane(root.position - origin, Vector3.up);
        travel = Vector3.ClampMagnitude(travel, 0.75f);
        // The lead foot advances first; the trailing foot catches up afterward.
        float lead = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.65f, progress));
        float trail = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1f, progress));
        float lp = leftLead ? lead : trail;
        float rp = leftLead ? trail : lead;
        // Heavy retains its proven displacement-driven trajectory. Light attacks use fixed landing targets.
        bool heavy = stepDistance >= 0.59f;
        Vector3 stride = heavy ? travel : stepDirection * allowedDistance;
        float yaw = Quaternion.Angle(captureHeading, root.rotation);
        // Keep each contact's own destination. Only the airborne or not-yet-started
        // foot can steer; after the landing lock it cannot chase camera movement.
        Quaternion headingDelta = root.rotation * Quaternion.Inverse(captureHeading);
        Vector3 baseTravel = heavy ? travel : root.forward * allowedDistance;
        Vector3 leftGoal = origin + headingDelta * (leftAnchor - origin) + baseTravel;
        Vector3 rightGoal = origin + headingDelta * (rightAnchor - origin) + baseTravel;
        if (yaw < 8f) { leftGoal = leftAnchor + stride; rightGoal = rightAnchor + stride; }
        UpdateLanding(ref leftLanding, ref leftLandingRotation, ref leftLocked, leftGoal,
            headingDelta * leftRotation, lp, dt);
        UpdateLanding(ref rightLanding, ref rightLandingRotation, ref rightLocked, rightGoal,
            headingDelta * rightRotation, rp, dt);
        Vector3 lt = Vector3.Lerp(leftAnchor, leftLanding, lp);
        Vector3 rt = Vector3.Lerp(rightAnchor, rightLanding, rp);
        float lift = heavy ? Mathf.Min(0.12f, travel.magnitude * 0.35f) : stepLift * Mathf.Clamp01(allowedDistance / Mathf.Max(0.01f, stepDistance));
        Quaternion lr = Quaternion.Slerp(leftRotation, leftLandingRotation, lp);
        Quaternion rr = Quaternion.Slerp(rightRotation, rightLandingRotation, rp);
        Constrain(ref lt, ref lr, leftHeight, Mathf.Sin(lp * Mathf.PI) * lift);
        Constrain(ref rt, ref rr, rightHeight, Mathf.Sin(rp * Mathf.PI) * lift);
        float lower = Mathf.Clamp(Mathf.Min(lt.y - l.y, rt.y - r.y), -0.12f, 0f);
        pelvisOffset = Mathf.MoveTowards(pelvisOffset, lower * weight, dt * 0.8f);
        animator.bodyPosition += Vector3.up * pelvisOffset;
        finalLeft = lt;
        finalRight = rt;
        finalLeftRotation = lr;
        finalRightRotation = rr;
        hasTargets = true;
        lastLeft = Vector3.Lerp(l, lt, weight);
        lastRight = Vector3.Lerp(r, rt, weight);
        Apply(AvatarIKGoal.LeftFoot, lt, lr);
        Apply(AvatarIKGoal.RightFoot, rt, rr);
    }

    private static void UpdateLanding(ref Vector3 landing, ref Quaternion rotation, ref bool locked,
        Vector3 goal, Quaternion goalRotation, float progress, float dt)
    {
        if (locked) return;
        if (progress >= 0.85f) { locked = true; return; }
        landing = Vector3.MoveTowards(landing, goal, dt * 3f);
        rotation = Quaternion.RotateTowards(rotation, goalRotation, dt * 540f);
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
