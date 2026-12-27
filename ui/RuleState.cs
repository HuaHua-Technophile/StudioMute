using System.Text.Json;

namespace StudioMute;

// Startup.exe returns method and role flags only for get. A set command
// succeeds only on zero. Bit 4 denotes an inactive registration.
internal static class StartupResult
{
    internal static bool Valid(string command,int code) =>
        command=="get" ? code is >=0 and <=31 : code==0;
    internal static bool Inactive(int code) => (code & 16)!=0;
}

internal static class CoreCallPolicy
{
    // The UI deadline limits how long we wait for a reply. Some commands own
    // the listener handoff and must finish even if the window stops waiting.
    internal static bool CanTerminateTree(string command) => command is not ("save" or "ensure");
}

sealed class Rule
{
    // A missing ID denotes an older single-rule file. It must be stable across
    // deserializations, including the comparison after a drag or external edit.
    public string id {get;set;}="";
    [System.Text.Json.Serialization.JsonRequired]
    public string host {get;set;}="local";
    public string label {get;set;}="控制规则1--未选择通道";
    public bool enabled {get;set;}=true;
    [System.Text.Json.Serialization.JsonRequired]
    public int track {get;set;}=2;
    public int[] tracks {get;set;}=[];
    public string song {get;set;}="";
    public string trackId {get;set;}="";
    public string[] trackIds {get;set;}=[];
    public string group {get;set;}="all";
    public string toggleKey {get;set;}="";
    public string muteKey {get;set;}="";
    public string liveKey {get;set;}="";
    public string holdMuteKey {get;set;}="";
    public string holdLiveKey {get;set;}="";
    public string apps {get;set;}="";
    public string screen {get;set;}="";
    public string position {get;set;}="top-left";
    public string mode {get;set;}="muted";
    public string style {get;set;}="pill";
    public string color {get;set;}="#BC3348";
    public string liveColor {get;set;}="#117D60";
    public string warnColor {get;set;}="#A1560B";
    public int opacity {get;set;}=92;
    public int size {get;set;}=18;
    public int x {get;set;}=24;
    public int y {get;set;}=24;
    public int radius {get;set;}=18;
    public int duration {get;set;}=2000;
    public bool through {get;set;}=true;
    public bool draggable {get;set;}
    public bool excludeCapture {get;set;}
    public bool topmost {get;set;}=true;
    public bool animate {get;set;}
    public bool advertise {get;set;}
    public Rule[] rules {get;set;}=[];
    public Rule Copy()=>JsonSerializer.Deserialize<Rule>(JsonSerializer.Serialize(this))!;
    // The first row owns the global overlay. Keep the existing wire format so
    // older readers also receive the same appearance for every control.
    internal void CopyOverlayFrom(Rule source){
        screen=source.screen;position=source.position;x=source.x;y=source.y;
        mode=source.mode;style=source.style;duration=source.duration;
        color=source.color;liveColor=source.liveColor;warnColor=source.warnColor;
        opacity=source.opacity;size=source.size;radius=source.radius;
        through=source.through;draggable=source.draggable;excludeCapture=source.excludeCapture;
        topmost=source.topmost;animate=source.animate;
    }
    internal static void ShareOverlay(IReadOnlyList<Rule> rows){
        for(int i=1;i<rows.Count;i++)rows[i].CopyOverlayFrom(rows[0]);
    }
    public IEnumerable<string> Keys()=>[toggleKey,muteKey,liveKey,holdMuteKey,holdLiveKey];

    internal bool HasChannelIds()=>!string.IsNullOrWhiteSpace(song)&&!string.IsNullOrWhiteSpace(trackId)&&
        trackIds!=null&&tracks!=null&&trackIds.Length==tracks.Length&&
        !trackIds.Any(string.IsNullOrWhiteSpace)&&
        trackIds.Prepend(trackId).Distinct(StringComparer.OrdinalIgnoreCase).Count()==trackIds.Length+1;

    internal bool MatchesChannels(Func<int,string,bool> matches)=>
        HasChannelIds()&&matches(track,trackId)&&tracks.Zip(trackIds,matches).All(ok=>ok);

    static (string screen,string position,int x,int y) LocationOf(Rule r)=>(r.screen,r.position,r.x,r.y);

    // Validate the entire batch before mutating any editor object. Reordered or
    // removed draft rules must not receive a different rule's drag location.
    internal static void MergePositions(Rule[] before, Rule[] after, IReadOnlyList<Rule> editor)
    {
        const string changed="通道绑定已在其他窗口更改，请重新打开设置。";
        if(before.Length!=after.Length)throw new IOException(changed);
        var updates=new List<(Rule target,Rule incoming)>();
        for(int i=0;i<after.Length;i++){
            var original=before[i];
            var incoming=after[i];
            var test=incoming.Copy();
            (test.screen,test.position,test.x,test.y)=LocationOf(original);
            if(JsonSerializer.Serialize(test)!=JsonSerializer.Serialize(original))throw new IOException(changed);
            if(LocationOf(incoming)==LocationOf(original))continue;
            var target=editor.FirstOrDefault(r=>r.id==original.id);
            if(target==null||LocationOf(target)==LocationOf(incoming))continue;
            if(LocationOf(target)!=LocationOf(original))
                throw new IOException("同一浮窗位置已在其他窗口更改。请撤销更改后重新调整，或重新打开设置。");
            updates.Add((target,incoming));
        }
        foreach(var (target,incoming) in updates)
            (target.screen,target.position,target.x,target.y)=LocationOf(incoming);
    }
}
