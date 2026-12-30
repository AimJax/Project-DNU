#if UNITY_EDITOR || DEBUG
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;
using static UnityEngine.GUILayout;

public partial class ThirdPersonCamera
{
    private Vector3 debugPivot,debugDesired;
    private float debugActualDistance;
    private Vector2? original;
    private bool showObstruction;
    internal bool Modified=>original.HasValue || showObstruction;
    internal void ResetView()
    {
        if(original.HasValue){distance=original.Value.x;lockShoulderOffset=original.Value.y;}
        original=null;showObstruction=false;
    }
    internal void Controls(DevConsole c)
    {
        float wanted=(debugDesired-debugPivot).magnitude;
        c.Info($"Owner {playerInput?.name}    Lock {IsLockedOn}    Target {(LockTarget?LockTarget.name:"None")}\nActual {debugActualDistance:F2} m    Obstructed {debugActualDistance+.01f<wanted}");
        showObstruction=Toggle(showObstruction,"Visualize camera obstruction");
        Label($"Distance   {distance:F2} m");
        var d=HorizontalSlider(distance,1,10);
        Label($"Lock shoulder   {lockShoulderOffset:F2} m");
        var s=HorizontalSlider(lockShoulderOffset,0,4);
        if(d!=distance || s!=lockShoulderOffset){original??=new Vector2(distance,lockShoulderOffset);distance=d;lockShoulderOffset=s;}
        if(Button("Reset camera",Height(29))) ResetView();
    }
    internal void ObstructionGraph()
    {
        if(!showObstruction || !viewCamera)return;
        var r=viewCamera.pixelRect;
        var rect=new Rect(r.x+12,Screen.height-r.yMax+6,Mathf.Min(235,r.width-24),21);
        float length=(debugDesired-debugPivot).magnitude;
        var color=GUI.color;
        GUI.color=Color.red;GUI.DrawTexture(rect,Texture2D.whiteTexture);
        GUI.color=new Color(.12f,.48f,.36f);
        GUI.DrawTexture(new Rect(rect.x,rect.y,rect.width*Mathf.Clamp01(debugActualDistance/Mathf.Max(.001f,length)),rect.height),Texture2D.whiteTexture);
        GUI.color=color;GUI.Label(rect,$" Camera   {debugActualDistance:F2} / {length:F2} m");
    }
}

internal sealed class MovementTab : IDevTab
{
    public string Title=>"Movement";
    public void Draw(DevConsole c)
    {
        var m=c.Move;
        var b=c.User.GetComponent<CharacterController>();
        var input=c.User.actions.FindAction("Gameplay/Move",false);
        var v=m.HorizontalVelocity+Vector3.up*m.VerticalVelocity;
        string gait=m.IsCrouching?"Crouching":m.HorizontalSpeed<.05f?"Idle":m.HorizontalSpeed>m.JogSpeed+.1f?"Sprinting":m.HorizontalSpeed>m.WalkSpeed+.15f?"Jogging":"Walking";
        c.Section("Locomotion    /    "+gait);
        c.Info($"Velocity {v:F2} m/s    Input {input?.ReadValue<Vector2>()}\nHorizontal {m.HorizontalSpeed:F2} m/s    Vertical {m.VerticalVelocity:F2} m/s\nGrounded {m.IsGrounded}    Physical contact {m.IsPhysicallyGrounded}\nPosture {m.CurrentPosture}    Combat gait {m.CombatMovementActive}    Lock {m.IsLockedOn}\nDodge {c.P.IsDodging}    Collision {b.enabled && b.detectCollisions}    Contacts {b.collisionFlags}");
        c.Section("Viewport");
        c.P.motionHud=Toggle(c.P.motionHud,"Speed, posture and grounding");
        c.P.bodyHud=Toggle(c.P.bodyHud,"Character controller bounds");
        c.Info("Gait is inferred from speed. Keyboard input is suspended while the console is open.");
    }
}

internal sealed class CameraTab : IDevTab
{
    public string Title=>"Camera & visuals";

    internal static void Animation(DevConsole c)
    {
        var a=c.P.Rig;if(!a || !a.isInitialized)return;
        var clips=c.Clips;
        a.GetCurrentAnimatorClipInfo(0,clips);
        var info=a.GetCurrentAnimatorStateInfo(0);
        c.Info($"Clip {(clips.Count>0?clips[0].clip.name:"Blending")}    Normalized {info.normalizedTime:F3}    Rate {a.speed:F2}");
    }
    public void Draw(DevConsole c)
    {
        c.Section("View    /    Player "+(c.User.playerIndex+1));
        if(c.View)c.View.Controls(c);
        c.Section("Animation");
        Animation(c);
        var p=c.P;var a=p.Rig;
        if(a)for(int i=0;i<a.layerCount;i++) c.Info($"{a.GetLayerName(i)}    {(i==0?1:a.GetLayerWeight(i)):F2}");
        BeginHorizontal();p.showBoxes=Toggle(p.showBoxes,"Hurtboxes");p.showBlade=Toggle(p.showBlade,"Blade");p.bodyHud=Toggle(p.bodyHud,"Body collision");EndHorizontal();
        BeginHorizontal();p.hideTrail=!Toggle(!p.hideTrail,"Strike trails");p.animatorHud=Toggle(p.animatorHud,"Animation state");EndHorizontal();
    }
}

internal sealed class InventoryTab : IDevTab
{
    public string Title=>"Inventory";
    private int index;
    private bool picking;
    private float amount=1;
    private IInteractable nearby;
    private PlayerInput last;
    private float pollAt;
    public void Draw(DevConsole c)
    {
        var bag=c.Bag;if(!bag){c.Info("No player inventory.");return;}
        c.Section($"Slots    {bag.Items.Count} occupied    /    {bag.maxSlots-bag.Items.Count} free");
        c.Info($"Owner {(bag.IsSpawned?bag.OwnerClientId.ToString():"Local")}    Inventory open {InventoryMenuFocus.IsOpen(c.User,InventoryMenuFocus.Menu.Inventory)}    Chest open {InventoryMenuFocus.IsOpen(c.User,InventoryMenuFocus.Menu.Chest)}");
        if(last!=c.User || Time.unscaledTime>=pollAt)
        {
            nearby=c.Interactions?c.Interactions.FindNearestInteractable(c.User):null;
            last=c.User;
            pollAt=Time.unscaledTime+.25f;
        }
        var obj=nearby is UnityEngine.Object u && !u ? null : nearby;
        c.Info(obj==null?"No interactable in range":$"{obj.InteractionPoint.name}    /    {obj.GetInteractionPrompt()}");
        if(obj is NetworkChest chest && chest.Storage)c.Info($"{chest.chestName}   {chest.Storage.Items.Count} / {chest.maxSlots} slots");
        if(obj is NetworkItemPickup pickup && pickup.item)c.Info($"{pickup.item.itemName} × {pickup.quantity}");
        if(obj is NetworkBehaviour nb && nb.IsSpawned)c.Info($"Object {nb.NetworkObjectId}   Owner {nb.OwnerClientId}");
        c.Section("Registered items");
        var items=bag.DebugCatalog;
        if(items!=null && items.Count>0){
            index=Mathf.Clamp(index,0,items.Count-1);
            var selected=items[index];
            if(Button((selected?selected.itemName:"Select item")+"   ▾",Height(27)))picking=!picking;
            if(picking)for(int i=0;i<items.Count;i++)if(items[i] && Button(items[i].itemName)){index=i;picking=false;}
            c.Value("Quantity",ref amount,1,99);
            if(selected)c.Action("Grant "+selected.itemName,()=>!c.H.InPair && !c.H.IsDead && bag.AddItem(selected,(int)amount));
        }
        c.Section("Stacks");
        for(int i=0;i<bag.Items.Count;i++){
            var entry=bag.Items[i];if(entry==null || !entry.item)continue;
            BeginHorizontal();c.Info($"{entry.item.itemName}    × {entry.quantity}");
            c.Action("Remove one",()=>!c.H.InPair && !c.H.IsDead && bag.RemoveItemFromStack(entry.stackID,entry.item,1));EndHorizontal();
        }
    }
}

internal sealed class NetworkTab : IDevTab
{
    public string Title=>"Networking";
    private float nextSample;
    private readonly System.Collections.Generic.Dictionary<ulong,ulong> latency=new();
    public void Draw(DevConsole c)
    {
        var p=c.P;
        c.Section(c.Mode+"    /    "+c.Role);
        c.Info($"Spawned {p.IsSpawned}    Gameplay authority {c.Authority}");
        if(c.Online){
            var n=c.Net;
            c.Info($"Local client {n.LocalClientId}    Owner {p.OwnerClientId}    Network object {p.NetworkObjectId}");
            var transport=n.NetworkConfig.NetworkTransport;
            bool sample=Time.unscaledTime>=nextSample;
            if(sample){latency.Clear();nextSample=Time.unscaledTime+1f;}
            foreach(ulong id in n.ConnectedClientsIds){
                string rtt="Unavailable";
                if(id!=n.LocalClientId && (n.IsServer || id==NetworkManager.ServerClientId) && transport){
                    if(sample){
                        ulong peer=n.IsServer?n.GetTransportIdFromClientId(id):transport.ServerClientId;
                        if(peer!=ulong.MaxValue) latency[id]=transport.GetCurrentRtt(peer);
                    }
                    if(latency.TryGetValue(id,out ulong ms) && ms>0)rtt=ms+" ms measured";
                }
                c.Info($"Client {id}    RTT {rtt}");
            }
        }
        c.Section("Combat synchronization");
        c.Info(p.SyncInfo);
        p.diagnosticsVisible=Toggle(p.diagnosticsVisible,"Strike snapshot overlay");
        p.showParry=Toggle(p.showParry,"Parry compensation overlay");
        p.showBlade=Toggle(p.showBlade,"Local and available server blade samples");
    }
}
#endif
