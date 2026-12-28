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
    private Quaternion stanceHeading;
    private float stanceWidth;
    private Vector3 leftCorrection, rightCorrection;
    private Vector3 leftCorrectionVelocity, rightCorrectionVelocity;
    private float leftPreviousProgress, rightPreviousProgress;
    private Quaternion lastLeftRotation, lastRightRotation;
    private bool pivotActive, pivotLeft;
    private float pivotElapsed;
    private Transform leftHip, rightHip, leftKnee, rightKnee;
    private float leftReach, rightReach;
    private bool leftRecovered, rightRecovered;
    private Vector3 pivotStart, pivotEnd;
    private Quaternion pivotStartRotation, pivotEndRotation;
    private readonly RaycastHit[] obstacleHits = new RaycastHit[32];

    public void Initialize(Animator source, Transform playerRoot, PlayerMovement playerMovement)
    {
        animator = source;
        root = playerRoot;
        movement = playerMovement;
        leftHip = source.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        rightHip = source.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        leftKnee = source.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        rightKnee = source.GetBoneTransform(HumanBodyBones.RightLowerLeg);
        leftReach = LegLength(leftHip, leftKnee, source.GetBoneTransform(HumanBodyBones.LeftFoot));
        rightReach = LegLength(rightHip, rightKnee, source.GetBoneTransform(HumanBodyBones.RightFoot));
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
            bool continuing = captured && weight > 0.01f && hasTargets;
            leftRotation = continuing ? lastLeftRotation : animator.GetIKRotation(AvatarIKGoal.LeftFoot);
            rightRotation = continuing ? lastRightRotation : animator.GetIKRotation(AvatarIKGoal.RightFoot);
            if (!continuing) { leftHeight = FootHeight(l); rightHeight = FootHeight(r); }
            leftCorrection = rightCorrection = Vector3.zero;
            leftCorrectionVelocity = rightCorrectionVelocity = Vector3.zero;
            leftPreviousProgress = rightPreviousProgress = 0f;
            pivotActive = false;
            origin = root.position;
            captureHeading = root.rotation;
            stanceHeading = root.rotation;
            stanceWidth = Mathf.Clamp(Vector3.Dot(rightAnchor - leftAnchor, root.right), 0.16f, 0.38f);
            leftLocked = rightLocked = false;
            leftRecovered = rightRecovered = false;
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
        // Keep contact influence continuous; turning alone never switches IK off.
        weight = Mathf.MoveTowards(weight, target, dt / (target > weight ? Mathf.Max(0.10f, engageTime) : 0.20f));
        if (!captured || weight <= 0.001f)
        {
            captured = false;
            hasTargets = false;
            if (phase < 0) capturedPhase = -1;
            pelvisOffset = 0f;
            pivotActive = false;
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
            lastLeftRotation = Quaternion.Slerp(animator.GetIKRotation(AvatarIKGoal.LeftFoot), finalLeftRotation, weight * 0.65f);
            lastRightRotation = Quaternion.Slerp(animator.GetIKRotation(AvatarIKGoal.RightFoot), finalRightRotation, weight * 0.65f);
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
        // Filter the stance heading, not the gameplay heading.
        stanceHeading = Quaternion.Slerp(stanceHeading, root.rotation, 1f - Mathf.Exp(-dt / 0.065f));
        float yaw = Quaternion.Angle(captureHeading, stanceHeading);
        float steer = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(4f, 18f, yaw));
        Quaternion headingDelta = stanceHeading * Quaternion.Inverse(captureHeading);
        Vector3 baseTravel = heavy ? travel : (stanceHeading * Vector3.forward) * allowedDistance;
        Vector3 leftGoal = Vector3.Lerp(leftAnchor + stride,
            origin + headingDelta * (leftAnchor - origin) + baseTravel, steer);
        Vector3 rightGoal = Vector3.Lerp(rightAnchor + stride,
            origin + headingDelta * (rightAnchor - origin) + baseTravel, steer);
        Vector3 side = stanceHeading * Vector3.right;
        // Constrain the destinations together, preserving a locked contact.
        Separate(ref leftGoal, ref rightGoal, side, stanceWidth, leftLocked, rightLocked);
        if (leftLocked) leftGoal = leftLanding;
        if (rightLocked) rightGoal = rightLanding;
        Separate(ref leftGoal, ref rightGoal, side, stanceWidth, leftLocked, rightLocked);
        UpdateLanding(ref leftLanding, ref leftLandingRotation, ref leftLocked, leftGoal,
            Quaternion.Slerp(leftRotation, headingDelta * leftRotation, steer), lp, dt);
        UpdateLanding(ref rightLanding, ref rightLandingRotation, ref rightLocked, rightGoal,
            Quaternion.Slerp(rightRotation, headingDelta * rightRotation, steer), rp, dt);
        Vector3 lt = Vector3.Lerp(leftAnchor, leftLanding, lp);
        Vector3 rt = Vector3.Lerp(rightAnchor, rightLanding, rp);
        // Protect the actual swing paths as well as their endpoints.
        // Only move airborne contacts; never drag a supporting foot sideways.
        Vector3 correctedLeft = lt, correctedRight = rt;
        Separate(ref correctedLeft, ref correctedRight, root.right, stanceWidth * 0.65f,
            lp <= 0.001f || lp >= 0.999f, rp <= 0.001f || rp >= 0.999f);
        SmoothContact(ref lt, correctedLeft, lp, ref leftPreviousProgress, ref leftCorrection, ref leftCorrectionVelocity, dt);
        SmoothContact(ref rt, correctedRight, rp, ref rightPreviousProgress, ref rightCorrection, ref rightCorrectionVelocity, dt);
        float lift = heavy ? Mathf.Min(0.12f, travel.magnitude * 0.35f) : stepLift * Mathf.Clamp01(allowedDistance / Mathf.Max(0.01f, stepDistance));
        Quaternion lr = Quaternion.Slerp(leftRotation, leftLandingRotation, lp);
        Quaternion rr = Quaternion.Slerp(rightRotation, rightLandingRotation, rp);
        float ll = Mathf.Sin(lp * Mathf.PI) * lift, rl = Mathf.Sin(rp * Mathf.PI) * lift;
        if (leftRecovered) { lt = leftLanding; lr = leftLandingRotation; ll = 0f; }
        if (rightRecovered) { rt = rightLanding; rr = rightLandingRotation; rl = 0f; }
        Pivot(ref lt, ref rt, ref lr, ref rr, ref ll, ref rl, lp, rp, dt);
        Constrain(ref lt, ref lr, leftHeight, ll);
        Constrain(ref rt, ref rr, rightHeight, rl);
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
        lastLeftRotation = Quaternion.Slerp(animator.GetIKRotation(AvatarIKGoal.LeftFoot), lr, weight * 0.65f);
        lastRightRotation = Quaternion.Slerp(animator.GetIKRotation(AvatarIKGoal.RightFoot), rr, weight * 0.65f);
        Apply(AvatarIKGoal.LeftFoot, lt, lr);
        Apply(AvatarIKGoal.RightFoot, rt, rr);
    }

    private static void SmoothContact(ref Vector3 point, Vector3 corrected, float p, ref float previous,
        ref Vector3 offset, ref Vector3 velocity, float dt)
    {
        if (p > 0.001f && p < 0.999f)
            offset = Vector3.SmoothDamp(offset, corrected - point, ref velocity, 0.055f, 3f, dt);
        else if (previous < 0.999f && p >= 0.999f) velocity = Vector3.zero;
        point += offset;
        previous = p;
    }

    private void Pivot(ref Vector3 l, ref Vector3 r, ref Quaternion lr, ref Quaternion rr,
        ref float ll, ref float rl, float lp, float rp, float dt)
    {
        float leftStrain = Strain(leftHip, leftReach, l);
        float rightStrain = Strain(rightHip, rightReach, r);
        bool emergency = Mathf.Max(leftStrain, rightStrain) > 0.91f;
        bool crossed = lp >= 0.999f && rp >= 0.999f && Vector3.Dot(r - l, root.right) < stanceWidth * 0.65f;
        if (!pivotActive && (emergency || crossed) && desiredWeight > 0.15f)
        {
            pivotLeft = emergency ? leftStrain >= rightStrain : Vector3.Dot(l - root.position, root.right) > -stanceWidth * 0.25f;
            pivotStart = pivotLeft ? l : r;
            pivotStartRotation = pivotLeft ? lr : rr;
            Transform hip = pivotLeft ? leftHip : rightHip;
            pivotEnd = hip != null ? hip.position : root.position + root.right * (pivotLeft ? -stanceWidth * 0.5f : stanceWidth * 0.5f);
            pivotEnd += root.forward * 0.08f;
            pivotEnd.y = pivotStart.y;
            if (Ground(pivotEnd, out RaycastHit ground)) pivotEnd.y = ground.point.y + (pivotLeft ? leftHeight : rightHeight);
            pivotEndRotation = Quaternion.AngleAxis(Vector3.SignedAngle(captureHeading * Vector3.forward, root.forward, Vector3.up), Vector3.up) * (pivotLeft ? leftRotation : rightRotation);
            pivotElapsed = 0f;
            pivotActive = true;
        }
        if (!pivotActive) return;
        pivotElapsed += dt;
        float t = Mathf.Clamp01(pivotElapsed / 0.20f);
        float eased = Mathf.SmoothStep(0f, 1f, t);
        Vector3 point = Vector3.Lerp(pivotStart, pivotEnd, eased);
        Quaternion rotation = Quaternion.Slerp(pivotStartRotation, pivotEndRotation, eased);
        if (pivotLeft) { l = point; lr = rotation; ll = Mathf.Sin(t * Mathf.PI) * 0.07f; }
        else { r = point; rr = rotation; rl = Mathf.Sin(t * Mathf.PI) * 0.07f; }
        if (t >= 1f)
        {
            if (pivotLeft) { leftLanding = pivotEnd; leftLandingRotation = pivotEndRotation; leftLocked = leftRecovered = true; }
            else { rightLanding = pivotEnd; rightLandingRotation = pivotEndRotation; rightLocked = rightRecovered = true; }
            pivotActive = false;
        }
    }

    private static void UpdateLanding(ref Vector3 landing, ref Quaternion rotation, ref bool locked,
        Vector3 goal, Quaternion goalRotation, float progress, float dt)
    {
        if (locked) return;
        if (progress >= 0.85f) { locked = true; return; }
        float follow = (1f - Mathf.Exp(-dt / 0.055f)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.60f, 0.85f, progress)));
        landing = Vector3.Lerp(landing, goal, follow);
        rotation = Quaternion.Slerp(rotation, goalRotation, follow);
    }

    private static void Separate(ref Vector3 left, ref Vector3 right, Vector3 side,
        float minimum, bool leftFixed, bool rightFixed)
    {
        float deficit = minimum - Vector3.Dot(right - left, side);
        if (deficit <= 0f || (leftFixed && rightFixed)) return;
        if (leftFixed) right += side * deficit;
        else if (rightFixed) left -= side * deficit;
        else { left -= side * (deficit * 0.5f); right += side * (deficit * 0.5f); }
    }

    private void Constrain(ref Vector3 point, ref Quaternion rotation, float height, float lift)
    {
        if (!Ground(point, out RaycastHit hit)) return;
        point.y = hit.point.y + height + lift;
        Vector3 up = rotation * Vector3.up;
        rotation = Quaternion.FromToRotation(up, hit.normal) * rotation;
    }

    private static float LegLength(Transform hip, Transform knee, Transform foot)
    {
        return hip != null && knee != null && foot != null ? Vector3.Distance(hip.position, knee.position) + Vector3.Distance(knee.position, foot.position) : 0f;
    }

    private static float Strain(Transform hip, float reach, Vector3 point)
    {
        return hip != null && reach > 0.01f ? Vector3.Distance(hip.position, point) / reach : 0f;
    }

    private void Apply(AvatarIKGoal goal, Vector3 point, Quaternion rotation)
    {
        animator.SetIKPositionWeight(goal, weight);
        animator.SetIKRotationWeight(goal, weight * 0.65f);
        bool left = goal == AvatarIKGoal.LeftFoot;
        Transform hip = left ? leftHip : rightHip;
        float reach = left ? leftReach : rightReach;
        if (hip != null && reach > 0.01f)
        {
            Vector3 delta = point - hip.position;
            point = hip.position + Vector3.ClampMagnitude(delta, reach * 0.98f);
        }
        animator.SetIKPosition(goal, point);
        animator.SetIKRotation(goal, rotation);
    }
}
