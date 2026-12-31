#if UNITY_EDITOR || DEBUG
using UnityEngine;
using Unity.Netcode;
using System.Linq;

public sealed partial class PlayerCombat
{
    private readonly NetworkVariable<ushort> equippedSword = new(0);
    private SwordDefinition activeDefinition;
    private SwordDefinition[] supported;
    internal SwordDefinition[] Swords => supported ??= Resources.LoadAll<SwordDefinition>("Swords")
        .Where(x => x.visual && x.visual.GetComponent<MeshFilter>() && x.visual.GetComponent<MeshRenderer>())
        .GroupBy(x => x.id).Where(g => g.Count()==1).Select(g => g.First()).OrderBy(x => x.id).ToArray();
    internal SwordDefinition Equipment => activeDefinition ?? Swords.FirstOrDefault(x => x.id == 0);
    internal string WeaponBalanceInfo
    {
        get
        {
            SwordDefinition d = Equipment;
            if (!d) return "No weapon balance definition";
            return $"Light damage  {20f * d.lightDamageMultiplier:F1} / {30f * d.lightDamageMultiplier:F1} (finisher)    Heavy  {45f * d.heavyDamageMultiplier:F1}    Riposte  {riposteDamage * d.riposteDamageMultiplier:F1}\n" +
                $"Stamina  light {lightStaminaCost * d.attackStaminaMultiplier:F1} / {finalLightStaminaCost * d.attackStaminaMultiplier:F1} / heavy {heavyStaminaCost * d.attackStaminaMultiplier:F1}\n" +
                $"Attack speed  {d.attackSpeedMultiplier:P0}    Recovery duration  {d.recoveryDurationMultiplier:P0}    Posture  {d.postureDamageMultiplier:P0}\n" +
                $"Hitstop light  {d.lightHitstopMultiplier:P0} / heavy  {d.heavyHitstopMultiplier:P0}    Impact feedback  {d.cameraImpactMultiplier:P0}\n" +
                $"Parry  {parryWindowSeconds * 1000f:F0} ms    Movement and dodge unchanged";
        }
    }
    internal string EquipmentInfo => $"{Equipment?.displayName}   /   {(sword && sword.parent == handSocket ? "Drawn" : "Stowed")}   /   {Equipment?.Profile}";
    internal string Segment => $"Blade {(bladeTipLocal-bladeBaseLocal).magnitude:F3} m    Radius {bladeRadius:F3} m    Calibrated {bladeReady}";
    internal bool CanEquip => DevConsole.Enabled && (Offline || IsSpawned && IsServer) && health && !health.IsDead &&
        !health.IsPostureBroken && !IsBusy && !Paired && !ReactionActive && !charging && !guardHeld &&
        sword && hipSeat && handSocket && bladeReady;
    internal bool Equip(SwordDefinition def)
    {
        if (!CanEquip || !def || !Swords.Contains(def)) return false;
        if (IsSpawned) equippedSword.Value = def.id;
        else ApplySword(def);
        return activeDefinition == def || def.id == 0 && !activeDefinition;
    }
    private void BeginEquipmentSync()
    {
        if (IsServer) equippedSword.Value = 0;
        equippedSword.OnValueChanged += SwordChanged;
        if (equippedSword.Value != 0 || activeDefinition) SwordChanged(0,equippedSword.Value);
    }
    private void EndEquipmentSync()
    {
        equippedSword.OnValueChanged -= SwordChanged;
        if (activeDefinition && sword) SwordChanged(0,0);
    }
    private void SwordChanged(ushort oldId, ushort id) => ApplySword(Swords.FirstOrDefault(x=>x.id==id));
    private void FitWeapon(Transform seat)
    {
        bool hand = seat == handSocket;
        sword.SetLocalPositionAndRotation(hand ? activeDefinition.handOffset : activeDefinition.seatOffset,
            Quaternion.Euler(hand ? activeDefinition.handEuler : activeDefinition.seatEuler));
        sword.localScale = Vector3.one;
    }
    private void ApplySword(SwordDefinition def)
    {
        if (!DevConsole.Enabled || !def || !sword || !sword.TryGetComponent<MeshFilter>(out var mesh) ||
            !sword.TryGetComponent<MeshRenderer>(out var renderer)) return;
        // Keep the seated transform, trail and authored references alive. Both prefabs are single static meshes.
        mesh.sharedMesh = def.visual.GetComponent<MeshFilter>().sharedMesh;
        renderer.sharedMaterials = def.visual.GetComponent<MeshRenderer>().sharedMaterials;
        activeDefinition = def;
        sword.name = def.visual.name.Replace("PF_", "");
        FitWeapon(sword.parent);
        bladeRadius = def.radius;
        bladeReady = ConfigureBlade();
        ResetBladeSweep();
        remoteBladeValid = false;
        if (strikeTrail) { strikeTrail.Clear(); strikeTrail.transform.localPosition = bladeTipLocal; }
        DevConsole.Record("Equipment",name+" equipped "+def.displayName);
    }

    internal bool unlimited => InfiniteStamina;
    internal Animator Rig => animator;
    internal string PhaseName => Current.ToString();
    internal string ReactionName => CurrentReaction.ToString();
    private int ComboIndex => Current == Phase.Light ? 1 : Current == Phase.Light2 ? 2 : Current == Phase.Light3 ? 3 : 0;
    internal string CombatInfo => $"{Current}    Combo {ComboIndex}    Frame {(Paired ? health.PairTime*30f : PhaseFrame):F1}    Buffered {queuedAttack}    Window {DiagnosticWindowActive}    Hitstop {HitstopActive}\n" +
        $"Block {GuardMovementActive}    Dodge {IsDodging}    Invulnerable {DodgeInvulnerable}    Paired {Paired}\n" +
        $"Parry {parryWindowSeconds*1000:F0} ms    {parryDiagnostic}\n" +
        $"Stamina costs    Light {lightStaminaCost * SwordMultiplier(SwordStat.AttackStamina):F1} / finisher {finalLightStaminaCost * SwordMultiplier(SwordStat.AttackStamina):F1} / heavy {heavyStaminaCost * SwordMultiplier(SwordStat.AttackStamina):F1} / roll {rollStaminaCost}\n" +
        $"Reaction {CurrentReaction}    {RiposteDebug()}";
    internal string SyncInfo => $"{(IsSpawned && !IsServer ? remoteDiagnosticReceivedAt < 0 ? "Awaiting server" : $"Server frame {remoteDiagnosticFrame:F1}   sample age {(Time.unscaledTime-remoteDiagnosticReceivedAt)*1000:F0} ms" : "Local authority")}\n{parryDiagnostic}\n{diagnosticLast}";
    internal string Eligibility(CombatHealth target) => Paired ? "Paired" : !WeaponDrawn ? "Stowed" :
        !RiposteWindow ? "Outside input window" : !CanStart() ? "Cannot start" : CheckRiposte(target) ?? "Eligible";
    internal bool DebugStamina(float value, bool toggle=false)
    {
        if (!DevConsole.Enabled || !(Offline || IsSpawned && IsServer) || Paired || !float.IsFinite(value)) return false;
        if (toggle) ApplyInfiniteStaminaToggle(); else SetStamina(value);
        return true;
    }
    internal bool ClearCombat()
    {
        if (!DevConsole.Enabled || !(Offline || IsSpawned && IsServer) || !health || health.IsDead || Paired || ReactionActive ||
            Handling || IsDodging || IsStrikePhase || HitstopActive || IsGuardBrokenPhase) return false;
        charging = guardHeld = blockedPending = parried = false;
        bufferedDodge = 0;
        pendingParryUntil = 0;
        CancelTurn();
        SetPhase(WeaponDrawn ? Phase.Ready : Phase.Stowed);
        return true;
    }
    internal bool motionHud, bodyHud, animatorHud;
    internal void ClearDisplay()
    {
        motionHud = bodyHud = animatorHud = diagnosticsVisible = showBlade = showBoxes =
            showWindow = showRiposte = showParry = hideTrail = false;
    }
    internal void MotionOverlay(Camera cam)
    {
        if (motionHud) GUI.Box(new Rect(5,cam.pixelHeight-90,320,26),
            $"{movement.CurrentPosture}   {movement.HorizontalSpeed:F2} m/s   Ground {movement.IsPhysicallyGrounded}");
        if (animatorHud && animator) GUI.Box(new Rect(5,cam.pixelHeight-120,320,26),
            $"{Current}   {animator.GetCurrentAnimatorStateInfo(0).normalizedTime:F3}");
        if (!bodyHud || !TryGetComponent<CharacterController>(out var body)) return;
        var center = transform.TransformPoint(body.center);
        var half = Vector3.up * (body.height*.5f-body.radius);
        for (int i=0;i<16;i++)
        {
            Vector3 q=Quaternion.Euler(0,i*22.5f,0)*Vector3.right*body.radius;
            Vector3 r=Quaternion.Euler(0,22.5f,0)*q;
            DrawDiagnosticLine(cam,center+q-half,center+q+half,Color.yellow);
            DrawDiagnosticLine(cam,center+q+half,center+r+half,Color.yellow);
            DrawDiagnosticLine(cam,center+q-half,center+r-half,Color.yellow);
        }
    }
}

public sealed partial class CombatHealth
{
    internal bool Dummy => trainingDummy;
    internal string PairOwner => !InPair ? "None" : claimant ? claimant.name : IsSpawned && !IsServer ? "Server claim" : "Attacker";
    internal string ReactionLabel => impactCombat ? impactCombat.ReactionName : DummyReaction.ToString();
    internal float Regen => trainingRegenerationPerSecond;
    private float? savedRegen;
    internal bool Test(string command,float amount=0)
    {
        if (!DevConsole.Enabled || !isActiveAndEnabled || !CanModifyHealth() || InPair || !float.IsFinite(amount)) return false;
        switch(command)
        {
            case "Restore HP": return TryRestoreFullHealth();
            case "Revive": return TryRevive();
            case "Set HP":
                if (IsDead) return false;
                SetHealth(Mathf.Clamp(amount,1,MaxHealth)); break;
            case "Test damage":
                bool broken = IsPostureBroken;
                if (!TryApplyDamage(amount)) return false;
                RegisterDamageReaction(null,amount,broken,false); break;
            case "Reset posture": CompletePostureBreak(); SetPosturePressure(0); break;
            case "Set pressure":
            case "Break posture":
                if (IsDead || IsGroundReaction(DummyReaction) || impactCombat && impactCombat.ReactionActive) return false;
                CompletePostureBreak();
                SetPosturePressure(0);
                if (command=="Break posture" || amount>=MaxPosture) ForcePostureBreak();
                else AddPosturePressure(amount);
                break;
            case "Set regen":
                if (!trainingDummy) return false;
                savedRegen ??= trainingRegenerationPerSecond;
                trainingRegenerationPerSecond = Mathf.Clamp(amount,0,100); break;
            case "Reset dummy":
                if (!trainingDummy) return false;
                trainingRegenerationPerSecond = savedRegen ?? trainingRegenerationPerSecond;
                savedRegen=null;
                if (IsDead) TryRevive(); else TryRestoreFullHealth();
                ResetPosture(); break;
            default: return false;
        }
        return true;
    }
}
#endif
