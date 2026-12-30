using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public partial class ThirdPersonCamera : MonoBehaviour
{
    [Header("Target")]
    [SerializeField] private Transform target;
    [SerializeField] private float targetHeight = 0.7f;

    [Header("Camera Settings")]
    [SerializeField] private float sensitivity = 0.15f;
    [SerializeField] private float gamepadSensitivity = 180f;
    [SerializeField] private float distance = 4f;

    [Header("Crouch Camera")]
    [SerializeField, Min(0f)] private float crouchHeightOffset = 0.4f;
    [SerializeField, Min(0.01f)] private float crouchSmoothTime = 0.05f;

    [Header("Vertical Rotation")]
    [SerializeField] private float minPitch = -30f;
    [SerializeField] private float maxPitch = 70f;

    [Header("Camera Collision")]
    [SerializeField] private float collisionRadius = 0.2f;
    [SerializeField] private LayerMask collisionMask;

    [Header("Target Lock-On")]
    [SerializeField, Min(2f)] private float lockRange = 20f;
    [SerializeField, Min(0f)] private float releaseExtraRange = 3f;
    [SerializeField, Range(0.05f, 1f)] private float lockYawSmoothTime = 0.18f;
    [SerializeField, Range(0.05f, 1f)] private float lockPitchSmoothTime = 0.15f;
    [SerializeField, Min(0f)] private float occlusionGraceSeconds = 0.8f;
    [SerializeField] private bool allowPlayerTargets;
    [SerializeField, Range(0.1f, 1f)] private float attackLookMultiplier = 0.5f;

    private readonly RaycastHit[] lineHits = new RaycastHit[64];
    private readonly List<CombatHealth> candidates = new List<CombatHealth>(32);
    private PlayerInput playerInput;
    private PlayerMovement playerMovement;
    private PlayerCombat combat;
    private CombatHealth ownHealth;
    private CombatHealth lockedTarget;
    private Camera viewCamera;
    private InputAction lookAction;
    private InputAction lockAction;

    private float yaw;
    private float pitch = 15f;
    [SerializeField, Min(0f)] private float lockShoulderOffset = 2.35f;
    [SerializeField, Range(0f, 60f)] private float lockMinimumPitch = 10f;
    [SerializeField, Range(0f, 20f)] private float lockViewDownTilt = 5f;
    [SerializeField, Min(0.01f)] private float lockReleaseSmoothTime = 0.30f;
    private Quaternion lockAimCorrection = Quaternion.identity;
    private float lockFramingWeight;
    private float lockFramingVelocity;
    private float yawVelocity;
    private float pitchVelocity;
    private float currentLookMultiplier = 1f;
    private float currentTargetHeight;
    private float targetHeightVelocity;
    private float lastVisibleAt;
    private float mouseSwipe;
    private float nextSwitchAt;
    private bool stickSwitchArmed = true;

    // Per-camera, local-only selection. Combat authority never trusts this target.
    public bool IsLockedOn => lockedTarget != null;
    public Transform LockTarget => lockedTarget != null ? lockedTarget.transform : null;

    private void Start()
    {
        if (target == null)
        {
            Debug.LogError("Camera target is missing.", this);
            enabled = false;
            return;
        }

        playerInput = target.GetComponent<PlayerInput>();
        if (playerInput == null)
        {
            Debug.LogError("Target has no Player Input.", this);
            enabled = false;
            return;
        }

        playerMovement = target.GetComponent<PlayerMovement>();
        combat = target.GetComponent<PlayerCombat>();
        ownHealth = target.GetComponent<CombatHealth>();
        viewCamera = GetComponent<Camera>();

        lookAction = playerInput.actions.FindAction("Gameplay/Look", true);
        lockAction = playerInput.actions.FindAction("Gameplay/LockOn", false);
        if (lockAction == null)
            Debug.LogError("Gameplay/LockOn action is missing from PlayerControls.", this);

        yaw = target.eulerAngles.y;
        currentTargetHeight = GetDesiredTargetHeight();
        targetHeightVelocity = 0f;
        UpdateCursorState();
    }

    private void OnDisable()
    {
        lockedTarget = null;
        mouseSwipe = 0f;
        stickSwitchArmed = true;
        yawVelocity = 0f;
        pitchVelocity = 0f;
        lockFramingWeight = 0f;
        lockFramingVelocity = 0f;
        lockAimCorrection = Quaternion.identity;
    }

    private void UpdateCursorState()
    {
        if (playerInput.currentControlScheme == "KeyboardMouse")
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
    }

    private float GetDesiredTargetHeight()
    {
        float crouchAmount = playerMovement != null
            ? Mathf.Clamp01(playerMovement.CrouchAmount) : 0f;
        return targetHeight - crouchHeightOffset * crouchAmount;
    }

    private void UpdateCameraHeight()
    {
        currentTargetHeight = Mathf.SmoothDamp(
            currentTargetHeight,
            GetDesiredTargetHeight(),
            ref targetHeightVelocity,
            Mathf.Max(0.01f, crouchSmoothTime),
            Mathf.Infinity,
            Time.deltaTime);
    }

    private static Vector3 AimPoint(CombatHealth candidate)
    {
        return candidate.transform.position + Vector3.up * 1.25f;
    }

    private bool IsTargetEligible(CombatHealth candidate, float range)
    {
        if (candidate == null || candidate == ownHealth ||
            !candidate.gameObject.activeInHierarchy || candidate.IsDead ||
            (ownHealth != null && ownHealth.IsDead))
            return false;

        if (!allowPlayerTargets && candidate.GetComponent<PlayerMovement>() != null)
            return false;

        Vector3 difference = candidate.transform.position - target.position;
        return difference.sqrMagnitude >= 0.25f && difference.sqrMagnitude <= range * range;
    }

    private bool HasLineOfSight(CombatHealth candidate)
    {
        Vector3 origin = target.position + Vector3.up * currentTargetHeight;
        Vector3 delta = AimPoint(candidate) - origin;
        float length = delta.magnitude;
        if (length < 0.01f) return true;

        int hitCount = Physics.RaycastNonAlloc(
            origin, delta / length, lineHits, length,
            ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = lineHits[i];
            if (hit.collider == null || hit.distance >= length - 0.1f) continue;
            Transform hitTransform = hit.collider.transform;
            if (hitTransform == target || hitTransform.IsChildOf(target) ||
                hitTransform == candidate.transform || hitTransform.IsChildOf(candidate.transform))
                continue;
            return false;
        }
        return true;
    }

    private void RefreshCandidates()
    {
        candidates.Clear();
        CombatHealth[] found = FindObjectsByType<CombatHealth>();
        foreach (CombatHealth candidate in found)
        {
            if (IsTargetEligible(candidate, lockRange) && HasLineOfSight(candidate))
                candidates.Add(candidate);
        }
    }

    private void AcquireTarget()
    {
        RefreshCandidates();
        CombatHealth best = null;
        float bestScore = float.PositiveInfinity;
        foreach (CombatHealth candidate in candidates)
        {
            Vector3 screen = viewCamera.WorldToViewportPoint(AimPoint(candidate));
            if (screen.z <= 0f || screen.x < 0.05f || screen.x > 0.95f ||
                screen.y < 0.05f || screen.y > 0.95f)
                continue;
            float score = Mathf.Abs(screen.x - 0.5f) * 2f +
                Mathf.Abs(screen.y - 0.5f) * 1.3f +
                Vector3.Distance(target.position, candidate.transform.position) * 0.008f;
            if (score >= bestScore) continue;
            best = candidate;
            bestScore = score;
        }
        SetTarget(best);
    }

    private void SetTarget(CombatHealth candidate)
    {
        lockedTarget = candidate;
        lastVisibleAt = Time.unscaledTime;
        mouseSwipe = 0f;
        nextSwitchAt = Time.unscaledTime + 0.22f;
        stickSwitchArmed = false;
    }

    private void SwitchTarget(int direction)
    {
        if (lockedTarget == null) return;
        RefreshCandidates();
        Vector3 currentDirection = lockedTarget.transform.position - target.position;
        float currentYaw = Mathf.Atan2(currentDirection.x, currentDirection.z) * Mathf.Rad2Deg;
        CombatHealth best = null;
        float bestScore = float.PositiveInfinity;
        foreach (CombatHealth candidate in candidates)
        {
            if (candidate == lockedTarget) continue;
            Vector3 delta = candidate.transform.position - target.position;
            float candidateYaw = Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
            float angle = Mathf.DeltaAngle(currentYaw, candidateYaw) * direction;
            if (angle <= 2f || angle > 140f) continue;
            float score = angle + delta.magnitude * 0.15f;
            if (score >= bestScore) continue;
            bestScore = score;
            best = candidate;
        }
        if (best != null) SetTarget(best);
    }

    private void ValidateTarget()
    {
        if (lockedTarget == null) return;
        if (!IsTargetEligible(lockedTarget, lockRange + releaseExtraRange))
        {
            SetTarget(null);
            return;
        }
        if (HasLineOfSight(lockedTarget))
            lastVisibleAt = Time.unscaledTime;
        else if (Time.unscaledTime - lastVisibleAt > occlusionGraceSeconds)
            SetTarget(null);
    }

    private void ProcessTargetInput(Vector2 lookInput, bool gamepad)
    {
        if (lockAction != null && lockAction.WasPressedThisFrame())
        {
            if (lockedTarget != null) SetTarget(null);
            else AcquireTarget();
            return;
        }
        if (lockedTarget == null) return;
        if (gamepad)
        {
            if (Mathf.Abs(lookInput.x) < 0.35f) stickSwitchArmed = true;
            if (stickSwitchArmed && Mathf.Abs(lookInput.x) > 0.78f &&
                Mathf.Abs(lookInput.x) > Mathf.Abs(lookInput.y) * 1.2f &&
                Time.unscaledTime >= nextSwitchAt)
            {
                stickSwitchArmed = false;
                SwitchTarget(lookInput.x > 0f ? 1 : -1);
                nextSwitchAt = Time.unscaledTime + 0.25f;
            }
        }
        else
        {
            // Ignore slow camera movement; a deliberate quick horizontal mouse swipe switches.
            mouseSwipe = mouseSwipe * Mathf.Exp(-Time.unscaledDeltaTime / 0.11f) + lookInput.x;
            if (Mathf.Abs(mouseSwipe) >= 65f && Time.unscaledTime >= nextSwitchAt)
            {
                int direction = mouseSwipe > 0f ? 1 : -1;
                mouseSwipe = 0f;
                SwitchTarget(direction);
                nextSwitchAt = Time.unscaledTime + 0.25f;
            }
        }
    }

    private Vector3 CameraOffset(Quaternion rotation, float aspect)
    {
        float shoulder = lockShoulderOffset * lockFramingWeight * Mathf.Clamp(aspect / 1.45f, .72f, 1f);
        return rotation * new Vector3(shoulder, 0, -distance);
    }

    private void LateUpdate()
    {
        if (target == null || playerInput == null || !playerInput.inputIsActive ||
            playerInput.currentActionMap == null ||
            playerInput.currentActionMap.name != "Gameplay" || lookAction == null)
            return;

        Vector2 lookInput = lookAction.ReadValue<Vector2>();
        bool usingGamepad = playerInput.currentControlScheme == "Gamepad";
        UpdateCameraHeight();
        ValidateTarget();
        ProcessTargetInput(lookInput, usingGamepad);
        lockFramingWeight = Mathf.SmoothDamp(lockFramingWeight,
            lockedTarget != null ? 1f : 0f, ref lockFramingVelocity,
            lockedTarget != null ? 0.18f : lockReleaseSmoothTime);

        if (lockedTarget != null)
        {
            Vector3 pivot = target.position + Vector3.up * currentTargetHeight;
            Vector3 toEnemy = AimPoint(lockedTarget) - pivot;
            if (toEnemy.sqrMagnitude > 0.001f)
            {
                float wantedYaw = Mathf.Atan2(toEnemy.x, toEnemy.z) * Mathf.Rad2Deg;
                float horizontal = new Vector2(toEnemy.x, toEnemy.z).magnitude;
                float wantedPitch = -Mathf.Atan2(toEnemy.y, horizontal) * Mathf.Rad2Deg;
                yaw = Mathf.SmoothDampAngle(yaw, wantedYaw, ref yawVelocity, lockYawSmoothTime);
                pitch = Mathf.SmoothDampAngle(pitch, Mathf.Clamp(Mathf.Max(wantedPitch, lockMinimumPitch), minPitch, maxPitch),
                    ref pitchVelocity, lockPitchSmoothTime);
            }
        }
        else
        {
            yawVelocity = 0f;
            pitchVelocity = 0f;
            float lookMultiplier = usingGamepad ? gamepadSensitivity * Time.deltaTime : sensitivity;
            float wantedMultiplier = combat != null && combat.AttackTurnSpeed > 0f
                ? attackLookMultiplier : 1f;
            currentLookMultiplier = Mathf.Lerp(
                currentLookMultiplier, wantedMultiplier,
                1f - Mathf.Exp(-Time.deltaTime / 0.08f));
            lookMultiplier *= currentLookMultiplier;

            if (usingGamepad || Cursor.lockState == CursorLockMode.Locked)
            {
                yaw += lookInput.x * lookMultiplier;
                pitch -= lookInput.y * lookMultiplier;
            }
        }

        pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 pivotPosition = target.position + Vector3.up * currentTargetHeight;
        // Offset the camera rather than the target marker. Cast along the entire
        // offset path so shoulder framing cannot push the camera through walls.
        Vector3 cameraOffset = CameraOffset(rotation, viewCamera != null ? viewCamera.aspect : 1.78f);
        float desiredDistance = cameraOffset.magnitude;
        Vector3 direction = cameraOffset / Mathf.Max(0.001f, desiredDistance);
        float actualDistance = desiredDistance;
        if (Physics.SphereCast(pivotPosition, collisionRadius, direction,
            out RaycastHit hit, desiredDistance, collisionMask, QueryTriggerInteraction.Ignore))
            actualDistance = Mathf.Max(0.1f, hit.distance - 0.05f);

#if UNITY_EDITOR || DEBUG
        debugPivot = pivotPosition;
        debugDesired = pivotPosition + cameraOffset;
        debugActualDistance = actualDistance;
#endif
        transform.position = pivotPosition + direction * actualDistance;
        if (lockedTarget != null)
        {
            Vector3 aim = AimPoint(lockedTarget) - transform.position;
            if (aim.sqrMagnitude > 0.001f)
                lockAimCorrection = Quaternion.Inverse(rotation) * Quaternion.LookRotation(aim, Vector3.up);
        }
        // Retain the last local aim correction during release and fade it with
        // the shoulder offset, rather than dropping it on the unlock frame.
        rotation *= Quaternion.Slerp(Quaternion.identity, lockAimCorrection, lockFramingWeight);
        // Optical pitch only: do not alter the orbit or collision-tested position.
        rotation *= Quaternion.Euler(lockViewDownTilt * lockFramingWeight, 0f, 0f);
        float impulse = combat != null ? combat.CameraImpact : 0f;
        transform.rotation = rotation * Quaternion.Euler(
            -1.4f * impulse, 0.65f * impulse * Mathf.Sin(Time.unscaledTime * 70f), 0f);
    }

    private void OnGUI()
    {
#if UNITY_EDITOR || DEBUG
        ObstructionGraph();
#endif
        if (lockedTarget == null || viewCamera == null || !viewCamera.enabled ||
            playerInput == null || !playerInput.inputIsActive ||
            Event.current.type != EventType.Repaint)
            return;

        Vector3 point = viewCamera.WorldToScreenPoint(AimPoint(lockedTarget));
        Rect viewport = viewCamera.pixelRect;
        if (point.z <= 0f || point.x < viewport.xMin || point.x > viewport.xMax ||
            point.y < viewport.yMin || point.y > viewport.yMax)
            return;

        float x = point.x;
        float y = Screen.height - point.y;
        Color original = GUI.color;
        GUI.color = new Color(1f, 0.9f, 0.65f, 0.95f);
        Texture2D white = Texture2D.whiteTexture;
        // Local camera viewport and target screen point: independent couch co-op indicators.
        GUI.DrawTexture(new Rect(x - 15f, y - 15f, 10f, 2f), white);
        GUI.DrawTexture(new Rect(x - 15f, y - 15f, 2f, 10f), white);
        GUI.DrawTexture(new Rect(x + 5f, y - 15f, 10f, 2f), white);
        GUI.DrawTexture(new Rect(x + 13f, y - 15f, 2f, 10f), white);
        GUI.DrawTexture(new Rect(x - 15f, y + 13f, 10f, 2f), white);
        GUI.DrawTexture(new Rect(x - 15f, y + 5f, 2f, 10f), white);
        GUI.DrawTexture(new Rect(x + 5f, y + 13f, 10f, 2f), white);
        GUI.DrawTexture(new Rect(x + 13f, y + 5f, 2f, 10f), white);
        GUI.color = original;
    }
}
