#if UNITY_EDITOR || DEBUG
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using static UnityEngine.GUILayout;

internal sealed class DevEvents : IDevTab
{
    public string Title=>"Logs";
    private readonly List<(string category,string text)> events=new(150);
    private readonly string[] categories={"All","Combat","Damage","Equipment","Command","Engine"};
    private bool enabled=true;
    internal bool Combat=true;
    private int filter;
    internal void Add(string category,string text)
    {
        if(!enabled || (category=="Combat" && !Combat))return;
        if(events.Count>=150)events.RemoveAt(0);
        if(text.Length>500)text=text.Substring(0,500);
        events.Add((category,$"{Time.realtimeSinceStartup,7:F2}   {category}   {text}"));
    }
    private string Snapshot(DevConsole c)
    {
        var s=new StringBuilder(c.Summary).AppendLine().AppendLine(c.P.CombatInfo).AppendLine(c.P.SyncInfo);
        foreach(var entry in events)if(filter==0 || entry.category==categories[filter])s.AppendLine(entry.text);
        return s.ToString();
    }
    public void Draw(DevConsole c)
    {
        c.Section($"Event log    /    {events.Count} of 150");
        BeginHorizontal();enabled=Toggle(enabled,"Record");Combat=Toggle(Combat,"Combat events");
        if(Button("Clear"))events.Clear();
        if(Button("Copy snapshot"))GUIUtility.systemCopyBuffer=Snapshot(c);
        EndHorizontal();
        filter=Toolbar(filter,categories);
        for(int i=events.Count-1;i>=0;i--)
            if(filter==0||events[i].category==categories[filter])c.Info(events[i].text);
    }
}
#endif
