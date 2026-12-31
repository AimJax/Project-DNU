#if UNITY_EDITOR || DEBUG
using UnityEngine;
using UnityEngine.SceneManagement;
using static UnityEngine.GUILayout;

internal sealed class OverviewTab : IDevTab
{
    public string Title => "Overview";
    public void Draw(DevConsole c)
    {
        var p=c.P;var h=c.H;
        c.Section("Session    /    "+SceneManager.GetActiveScene().name);
        c.Info($"{c.Mode}    •    {c.LocalCount} local    •    {(c.Online?c.Net.ConnectedClientsIds.Count:c.LocalCount)} connected    •    {c.Role}\n"+
            $"Player {c.User.playerIndex+1}    {p.name}    Local owner {(!p.IsSpawned||p.IsOwner)}    {c.User.currentControlScheme}");
        c.Section("Live state");
        c.Info($"HP   {h.CurrentHealth:F0} / {h.MaxHealth}       Stamina   {p.CurrentStamina:F0} / {p.MaxStamina}       Pressure   {h.PosturePressure:F0} / {h.MaxPosture}");
        c.Info($"{p.EquipmentInfo}\nMovement {c.Move.isActiveAndEnabled}    Camera {c.View && c.View.enabled}    Combat {p.enabled}    Inventory {c.Bag && c.Bag.enabled}");
        c.Section("Selected player overrides");
        c.Info($"Health {h.DebugHealthMode}    Infinite stamina {p.unlimited}    Camera override {c.View && c.View.Modified}\n"+
            $"Blade {p.showBlade}    Hurtboxes {p.showBoxes}    Body {p.bodyHud}    Motion {p.motionHud}    Trail {!p.hideTrail}");
        c.Action("Reset player overrides and restore shortsword",()=>{
            if(h.InPair || p.Equipment && p.Equipment.id!=0 && !p.CanEquip)return false;
            if(p.Equipment && p.Equipment.id!=0 && !p.Equip(System.Array.Find(p.Swords,x=>x.id==0)))return false;
            p.ClearDisplay(); if(c.View)c.View.ResetView();
            if(p.unlimited)p.DebugStamina(0,true);
            return h.SetDebugMode(CombatDebugHealthMode.Normal);
        });
        if(!c.Authority)c.Info("Local displays only. Gameplay changes require the host.");
    }
}

internal class VitalTab : IDevTab
{
    public virtual string Title=>"Player";
    private float hp=80, damage=10, pressure=50,stamina=80;
    internal void Vitals(DevConsole c,CombatHealth h)
    {
        c.Info($"HP {h.CurrentHealth:F1} / {h.MaxHealth}   •   {(h.IsDead?"Dead":"Alive")}   •   Reaction {h.ReactionLabel}   •   Pressure {h.PosturePressure:F1} / {h.MaxPosture}");
        BeginHorizontal();c.Action("Restore HP",()=>h.Test("Restore HP"));c.Action("Revive",()=>h.Test("Revive"),h.IsDead);
        c.Action("Reset posture",()=>h.Test("Reset posture"));c.Action("Break posture",()=>h.Test("Break posture"));EndHorizontal();
        BeginHorizontal();c.Value("Health",ref hp,1,h.MaxHealth);c.Action("Set HP",()=>h.Test("Set HP",hp));EndHorizontal();
        BeginHorizontal();c.Value("Damage",ref damage,1,h.MaxHealth);c.Action("Test damage",()=>h.Test("Test damage",damage));EndHorizontal();
        BeginHorizontal();c.Value("Pressure",ref pressure,0,h.MaxPosture);c.Action("Set pressure",()=>h.Test("Set pressure",pressure));EndHorizontal();
    }
    public virtual void Draw(DevConsole c)
    {
        var h=c.H;var p=c.P;
        c.Section(p.PhaseName+"    /    "+p.Equipment?.displayName);
        Vitals(c,h);
        c.Section("Health mode    /    "+h.DebugHealthMode);
        BeginHorizontal();
        for(int i=0;i<3;i++){
            var mode=(CombatDebugHealthMode)i;
            c.Action(mode.ToString(),()=>h.SetDebugMode(mode),mode!=h.DebugHealthMode);
        }
        EndHorizontal();
        c.Section($"Stamina    /    {p.CurrentStamina:F1} of {p.MaxStamina}");
        BeginHorizontal();c.Value("Stamina",ref stamina,0,p.MaxStamina);c.Action("Set stamina",()=>p.DebugStamina(stamina));EndHorizontal();
        BeginHorizontal();c.Action("Restore stamina",()=>p.DebugStamina(p.MaxStamina));
        c.Action("Infinite stamina   "+(p.unlimited?"ON":"OFF"),()=>p.DebugStamina(0,true));EndHorizontal();
    }
}

internal sealed class TargetTab : VitalTab
{
    public override string Title=>"Target";
    private float regen=5;
    public override void Draw(DevConsole c)
    {
        c.Section("Combatants");
        if(Button("Select lock target    /    "+(c.Move.CombatTarget?c.Move.CombatTarget.name:"None")) && c.Move.CombatTarget)c.Target=c.Move.CombatTarget;
        foreach(var x in c.Targets)if(x && x!=c.H && x.isActiveAndEnabled &&
            Button((x==c.Target?"Selected    ":"")+x.name+"   /   "+(x.IsSpawned?"Owner "+x.OwnerClientId:"Local "+x.GetEntityId())))c.Target=x;
        var h=c.Target;
        if(!h || h==c.H)return;
        c.Section(h.name);
        c.Info($"Vulnerable {h.ValidVictim}    Break {h.BreakTimeLeft:F2}s    Claim {h.PairOwner}\nRiposte   {c.P.Eligibility(h)}");
        Vitals(c,h);
        if(!h.Dummy)return;
        BeginHorizontal();c.Value($"Regen {h.Regen:F1}/s",ref regen,0,100);c.Action("Set regen",()=>h.Test("Set regen",regen));EndHorizontal();
        c.Action("Reset dummy",()=>h.Test("Reset dummy"));
    }
}

internal sealed class CombatTab : IDevTab
{
    public string Title=>"Combat";
    public void Draw(DevConsole c)
    {
        var p=c.P;
        c.Section("Combat telemetry");
        c.Info(p.CombatInfo);
        CameraTab.Animation(c);
        c.Section("Overlays    /    selected viewport");
        BeginHorizontal();p.diagnosticsVisible=Toggle(p.diagnosticsVisible,"Strike details");p.showWindow=Toggle(p.showWindow,"Attack window");
        p.showBlade=Toggle(p.showBlade,"Blade");p.showBoxes=Toggle(p.showBoxes,"Hurtboxes");EndHorizontal();
        BeginHorizontal();p.showRiposte=Toggle(p.showRiposte,"Riposte");p.showParry=Toggle(p.showParry,"Parry");c.Events.Combat=Toggle(c.Events.Combat,"Session combat log");EndHorizontal();
        c.Info("Local blade in green, active hit window in red, server sample in orange.");
        BeginHorizontal();c.Action("Reset combat",p.ClearCombat);c.Action("Reset posture",()=>c.H.Test("Reset posture"));c.Action("Restore stamina",()=>p.DebugStamina(p.MaxStamina));EndHorizontal();
    }
}

internal sealed class EquipmentTab : IDevTab
{
    public string Title=>"Equipment";
    public void Draw(DevConsole c)
    {
        var p=c.P;
        c.Section("Active equipment");
        c.Info(p.EquipmentInfo+"\n"+p.Segment);
        c.Section("Active weapon balance");
        c.Info(p.WeaponBalanceInfo);
        c.Section("Registered weapons");
        foreach(var def in p.Swords){
            BeginHorizontal();
            c.Info($"{def.displayName}   /   {def.Classification}\nAnimation profile    {def.Profile}");
            c.Action(p.Equipment==def?"Equipped":"Equip "+def.displayName,()=>p.Equip(def),p.CanEquip&&p.Equipment!=def);
            EndHorizontal();Space(8);
        }
        if(!p.CanEquip)c.Info("Switching requires local authority and a living player in a stable drawn or stowed state.");
        p.showBlade=Toggle(p.showBlade,"Display calibrated blade");
    }
}
#endif
