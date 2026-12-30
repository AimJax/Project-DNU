#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using static UnityEngine.GUILayout;

internal interface IDevTab
{
    string Title {get;}
    void Draw(DevConsole c);
}

[DefaultExecutionOrder(-500),NoAutoStaticsCleanup]
internal sealed class DevConsole : MonoBehaviour
{
    private static DevConsole instance;
    private readonly List<IDevTab> tabs = new();
    internal void Register(IDevTab tab) => tabs.Add(tab);
    private readonly List<PlayerInput> locals = new();
    internal int LocalCount => locals.Count;
    internal PlayerInput User {get;private set;}
    internal PlayerCombat P {get;private set;}
    internal CombatHealth H {get;private set;}
    internal PlayerMovement Move {get;private set;}
    internal ThirdPersonCamera View {get;private set;}
    internal PlayerInventory Bag {get;private set;}
    internal PlayerInteraction Interactions {get;private set;}
    internal CombatHealth[] Targets = Array.Empty<CombatHealth>();
    internal CombatHealth Target;
    internal float FrameMs {get;private set;}
    internal readonly List<AnimatorClipInfo> Clips=new();
    internal readonly DevEvents Events = new();
    internal NetworkManager Net => NetworkManager.Singleton;
    internal bool Online => Net && Net.IsListening;
    internal static bool Enabled => Application.isEditor || Debug.isDebugBuild;
    internal bool Authority => Enabled && (!Online || Net.IsServer);
    internal string Role => Online ? Net.IsHost ? "Host" : Net.IsServer ? "Server" : "Client" : "Offline";
    internal string Mode => Online ? "Online co-op" : LocalCount>1 ? "Couch co-op" : "Singleplayer";
    internal string Summary => $"{Mode}   /   {Role}   /   P{User.playerIndex+1}   /   {P.PhaseName}   /   {P.EquipmentInfo}";
    private bool open, restoring, visible;
    private CursorLockMode cursor;
    private PlayerInput operatorInput;
    private InputActionMap previousMap;
    private int tab;
    private float refresh;
    private Vector2 scroll;
    private string status = "F8 closes the console. Simulation continues.";
    private GUIStyle heading,nav,body,caption;
    private readonly Color accent=new(.29f,.88f,.76f);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (instance || !Enabled) return;
        var root=new GameObject("DNU Developer Console");
        DontDestroyOnLoad(root);
        root.AddComponent<DevConsole>();
    }
    private void Awake()
    {
        if(!Enabled){enabled=false;return;}
        instance=this;
        Register(new OverviewTab()); Register(new VitalTab()); Register(new CombatTab());
        Register(new EquipmentTab()); Register(new TargetTab()); Register(new MovementTab());
        Register(new CameraTab()); Register(new InventoryTab()); Register(new NetworkTab()); Register(Events);
        Application.logMessageReceived+=Capture;
    }
    private void OnDestroy()
    {
        Application.logMessageReceived-=Capture;
        if(open || restoring) Restore();
        if(instance==this) instance=null;
    }
    private void Capture(string message,string stack,LogType type)
    {
        if(type!=LogType.Log) Record("Engine",type+" "+message);
    }
    internal static void Record(string category,string msg)
    {
        if(instance) instance.Events.Add(category,msg);
    }
    internal static void RecordPhase(PlayerCombat p,string msg)
    {
        if(instance && instance.Events.Combat) Record("Combat",p.name+" "+msg);
    }
    private void SelectPlayer(PlayerInput user)
    {
        User=user;
        P=user.GetComponent<PlayerCombat>(); H=user.GetComponent<CombatHealth>();
        Move=user.GetComponent<PlayerMovement>(); Bag=user.GetComponent<PlayerInventory>();
        View=user.GetComponentInChildren<ThirdPersonCamera>(true);
        Target=null;scroll=Vector2.zero;
        status="Inspecting player "+(user.playerIndex+1);
    }
    private void Refresh()
    {
        locals.Clear();
        foreach(var u in PlayerInput.all)
            if(u && u.isActiveAndEnabled && u.GetComponent<PlayerCombat>() && PlayerInteraction.HasLocalControl(u)) locals.Add(u);
        locals.Sort((a,b)=>a.playerIndex.CompareTo(b.playerIndex));
        if(locals.Count==0) return;
        if(!User || !locals.Contains(User) || !P) SelectPlayer(locals[0]);
        Targets=FindObjectsByType<CombatHealth>();
        if(!Interactions) Interactions=FindAnyObjectByType<PlayerInteraction>();
        if(!Target || Target==H || !Target.isActiveAndEnabled)
            Target=Array.Find(Targets,x=>x && x!=H && x.Dummy);
        refresh=Time.unscaledTime+.85f;
    }
    private void Toggle()
    {
        if(open){open=false;restoring=true;return;}
        if(restoring) return;
        Refresh();
        if(locals.Count==0) return;
        operatorInput=locals.Find(u=>u.devices.Contains(Keyboard.current) || u.devices.Contains(Mouse.current));
        if(!operatorInput) return;
        if(operatorInput.currentActionMap==null || operatorInput.currentActionMap.name!="Gameplay") return;
        cursor=Cursor.lockState;visible=Cursor.visible;
        previousMap=operatorInput.currentActionMap;
        operatorInput.currentActionMap=null;
        Cursor.lockState=CursorLockMode.None;Cursor.visible=true;
        open=true;
    }
    private void Restore()
    {
        if(operatorInput && operatorInput.isActiveAndEnabled && previousMap!=null && operatorInput.currentActionMap==null)
            operatorInput.currentActionMap=previousMap;
        previousMap=null;operatorInput=null;
        Cursor.lockState=cursor;Cursor.visible=visible;open=restoring=false;
    }
    private void OnDisable()
    {
        if(open || restoring) Restore();
    }
    private void Update()
    {
        FrameMs=Mathf.Lerp(FrameMs,Time.unscaledDeltaTime*1000,.08f);
        if(restoring && (Mouse.current==null || !Mouse.current.leftButton.isPressed && !Mouse.current.rightButton.isPressed)) Restore();
        if(Keyboard.current?.f8Key.wasPressedThisFrame==true) Toggle();
        if(!open) return;
        if(!operatorInput || !operatorInput.isActiveAndEnabled || !PlayerInteraction.HasLocalControl(operatorInput)){ Restore(); return; }
        if(!P || Time.unscaledTime>=refresh) Refresh();
        if(locals.Count==0) Restore();
    }
    internal void Action(string label,Func<bool> execute,bool can=true)
    {
        bool previous=GUI.enabled;
        GUI.enabled=previous && can;
        bool click=Button(label,Height(29));
        GUI.enabled=previous;
        if(!click)return;
        bool ok=Authority && P && User && PlayerInteraction.HasLocalControl(User) && (!Online || P.IsSpawned && P.IsServer) && execute();
        status=$"P{User.playerIndex+1}   /   {label}   /   "+(ok?"Applied":!Authority?"Host only":"Rejected in current state");
        Record("Command",status);
    }
    internal void Info(string text)=>Label(text,body);
    internal void Section(string title){Space(9);Label(title,heading);}
    internal void Value(string label,ref float value,float min,float max)
    {
        value=Mathf.Clamp(value,min,max);
        BeginHorizontal(); Label(label,Width(126));Space(5);
        BeginVertical();Space(6);value=Mathf.Round(HorizontalSlider(value,min,max));EndVertical();
        Label(value.ToString("0"),Width(50)); EndHorizontal();
    }
    private static void Fill(Rect r,Color c)
    {
        var was=GUI.color;GUI.color=c;GUI.DrawTexture(r,Texture2D.whiteTexture);GUI.color=was;
    }
    private void OnGUI()
    {
        if(!Enabled || !open || !P || !H || !User) return;
        if(nav==null){
            nav=new GUIStyle(GUI.skin.button){alignment=TextAnchor.MiddleLeft,fontSize=14,padding=new RectOffset(13,8,3,3)};
            body=new GUIStyle(GUI.skin.label){fontSize=14,wordWrap=true,richText=false};
            heading=new GUIStyle(body){fontStyle=FontStyle.Bold,fontSize=16};heading.normal.textColor=accent;
            caption=new GUIStyle(body){fontSize=13};caption.normal.textColor=new Color(.73f,.82f,.87f);
        }
        var matrix=GUI.matrix;int depth=GUI.depth;GUI.depth=-500;
        float scale=Mathf.Min(1.35f,Screen.width/820f,Screen.height/505f);
        GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
        float w=Mathf.Min(Screen.width/scale-18,1040), h=Mathf.Min(Screen.height/scale-18,700);
        var panel=new Rect((Screen.width/scale-w)/2,(Screen.height/scale-h)/2,w,h);
        GUI.BeginGroup(panel);
        Fill(new Rect(0,0,w,h),new Color(.05f,.078f,.108f,.988f));
        Fill(new Rect(0,0,167,h),new Color(.09f,.13f,.17f));
        Fill(new Rect(0,0,w,3),accent);
        GUI.Label(new Rect(15,15,150,31),"DNU    /    DEV",heading);
        GUI.Label(new Rect(183,17,w-465,27),Mode+"    /    "+Role+(Authority?"":"   •   Read only"),body);
        int slot=0;
        foreach(var u in locals){
            if(!u) continue;
            GUI.backgroundColor=u==User?accent:Color.white;
            if(GUI.Button(new Rect(w-264+slot*76,12,72,31),"P"+(u.playerIndex+1))) SelectPlayer(u);
            slot++;
        }
        GUI.backgroundColor=Color.white;
        if(GUI.Button(new Rect(w-103,12,89,31),"Close   F8"))Toggle();
        for(int i=0;i<tabs.Count;i++){
            float y=57+i*Mathf.Min(42,(h-95)/tabs.Count);
            if(i==tab){Fill(new Rect(0,y,3,34),accent);GUI.backgroundColor=accent;}
            if(GUI.Button(new Rect(9,y,148,34),tabs[i].Title,nav)){tab=i;scroll=Vector2.zero;GUI.FocusControl(null);}
            GUI.backgroundColor=Color.white;
        }
        GUI.Label(new Rect(15,h-32,145,24),$"{1000/Mathf.Max(FrameMs,.1f):0} FPS   {FrameMs:F1} ms",caption);
        GUI.Label(new Rect(184,h-33,w-192,30),status,caption);
        BeginArea(new Rect(181,54,w-197,h-98));
        scroll=BeginScrollView(scroll,false,true);
        BeginVertical(Width(w-229));tabs[tab].Draw(this);EndVertical();
        EndScrollView();EndArea();GUI.EndGroup();GUI.matrix=matrix;GUI.depth=depth;
    }
}
#endif
