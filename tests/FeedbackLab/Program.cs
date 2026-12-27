using StudioMute;

static void Require(bool valid, string reason)
{
    if (!valid) throw new InvalidOperationException(reason);
}

string path = Path.Combine(Path.GetTempPath(), $"StudioMute-feedback-{Guid.NewGuid():N}.log");
try
{
    await TransportChecks.Run();
    await ErrorChecks.Run();
    var draft=new FeedbackReport.Draft("音轨状态", true);
    Require(draft.IsUnsaved(null) && !draft.IsUnsaved(draft), "draft before and after export");
    Require((draft with {IncludeLogs=false}).IsUnsaved(draft), "changed export consent");
    Require(!(draft with {Description=" "}).IsUnsaved(draft), "empty draft");
    Require(StartupResult.Valid("get",0) && StartupResult.Valid("get",31) &&
        !StartupResult.Valid("get",32) && !StartupResult.Valid("get",-1), "startup get range");
    Require(StartupResult.Inactive(2|16) && StartupResult.Inactive(4|8|16) &&
        !StartupResult.Inactive(4|8), "disabled startup bit");
    Require(StartupResult.Valid("set none serve",0) && !StartupResult.Valid("set task serve",1) &&
        !StartupResult.Valid("set service setup",16), "startup set requires zero");

    var exportDir=Directory.CreateTempSubdirectory("StudioMute-export-");
    var exportFile=Path.Combine(exportDir.FullName,"report.txt");
    try{
        FeedbackReport.Export(exportFile,"原文");
        Require(File.ReadAllText(exportFile)=="原文", "create feedback report");
        if(OperatingSystem.IsWindows()){
            using(var held=File.Open(exportFile,FileMode.Open,FileAccess.Read,FileShare.Read)){
                try{
                    FeedbackReport.Export(exportFile,"new");
                    throw new InvalidOperationException("overwrote a locked report");
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
            }
            Require(File.ReadAllText(exportFile)=="原文" && exportDir.GetFiles().Length==1,
                "failed feedback export preserved original and cleaned temp");
        }
        FeedbackReport.Export(exportFile,"复测\n正文");
        Require(File.ReadAllText(exportFile)=="复测\n正文" && exportDir.GetFiles().Length==1,
            "replace without leftover temporary files");
    }finally{
        File.Delete(exportFile);
        exportDir.Delete();
    }

    Require(!CoreCallPolicy.CanTerminateTree("ensure") && !CoreCallPolicy.CanTerminateTree("save") &&
        CoreCallPolicy.CanTerminateTree("tracks"), "settings timeout preserves resident and save handoff");
    foreach(var outcome in Enum.GetValues<FeedbackOutcome>())
        Require(FeedbackReport.Acknowledged(outcome)==(outcome is FeedbackOutcome.Sent or FeedbackOutcome.Duplicate),
            "only confirmed reports resolve a feedback draft");
    var shared=new Rule {style="list", id="main"};
    var neighbor=shared.Copy();
    neighbor.id="other";neighbor.color="#123456";
    neighbor.track=7;neighbor.label="independent";neighbor.toggleKey="F9";
    foreach(Action<Rule> edit in new Action<Rule>[] {
        r=>r.size++,r=>r.radius++,r=>r.opacity--,r=>r.animate=true,
        r=>r.draggable=true,r=>r.topmost=false,r=>r.through=false,r=>r.excludeCapture=true,
        r=>r.position="bottom-left",r=>r.screen="all",r=>r.x++,r=>r.y++,r=>r.style="icon"})
    {
        var separate=neighbor.Copy();
        edit(separate);
        Rule.ShareOverlay(new[]{shared,separate});
        var expected=shared.Copy();
        expected.id="other";expected.track=7;expected.label="independent";expected.toggleKey="F9";
        Require(System.Text.Json.JsonSerializer.Serialize(separate)==System.Text.Json.JsonSerializer.Serialize(expected),
            "shared overlay preserves control identity and shortcut");
    }
    var linked=new Rule{song="Project",track=2,trackId="A",tracks=[4],trackIds=["B"]};
    Require(linked.MatchesChannels((i,id)=>i==2?id=="A":i==4&&id=="B"),"all channel identities match");
    Require(!linked.MatchesChannels((i,id)=>i==2),"reject changed extra channel");
    linked.trackIds=["A"];
    Require(!linked.HasChannelIds(),"duplicate channel");
    linked.trackIds=[];
    Require(!linked.HasChannelIds()&&!new Rule().HasChannelIds(),"missing channel identity");

    Rule[] baseline=[new(){id="a"},new(){id="b"}];
    Rule[] remote=[baseline[0].Copy(), baseline[1].Copy()];
    Rule[] editor=[baseline[1].Copy(), baseline[0].Copy()];
    editor[1].label="草稿";
    remote[0].x=100;
    remote[1].y=200;
    editor[0].y=300;
    try{
        Rule.MergePositions(baseline, remote, editor);
        throw new InvalidOperationException("divergent edits accepted");
    }catch(IOException){}
    Require(editor[1].x==baseline[0].x && editor[0].y==300, "partial update on conflict");
    editor[0].y=200;
    Rule.MergePositions(baseline, remote, editor);
    Require(editor[1].x==100 && editor[1].label=="草稿" && editor[0].y==200, "merge by id, retain draft");
    remote[1].track=7;
    try{
        Rule.MergePositions(baseline, remote, editor);
        throw new InvalidOperationException("non-location edit accepted");
    }catch(IOException){}

    var absent = FeedbackReport.ReadTail(path);
    Require(absent.Lines.Length == 0 && absent.Notice == "暂无记录", "absent");
    File.WriteAllText(path, "");
    Require(FeedbackReport.ReadTail(path).Notice == "暂无记录", "empty");
    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Require(FeedbackReport.ReadTail(path).Notice == "日志暂时无法读取", "locked");

    File.WriteAllText(path, new string('字', FeedbackReport.MaxBytes));
    var longLine = FeedbackReport.ReadTail(path);
    Require(longLine.Lines.Length == 0 && longLine.Notice!.Contains("过长"), "single huge line");
    File.WriteAllText(path, "prefix\nfirst\n"+new string('x',FeedbackReport.MaxBytes-6));
    Require(FeedbackReport.ReadTail(path).Lines[0]=="first", "complete first record at byte boundary");
    File.AppendAllLines(path, Enumerable.Range(0, 101).Select(i => $"line-{i}"));
    var tail = FeedbackReport.ReadTail(path);
    Require(tail.Lines.Length == 50 && tail.Lines[0] == "line-51" && tail.Lines[^1] == "line-100", "tail");
    string secret = @"C:\Users\Private\demo.song 192.0.2.1 ssh.example.test F8 private_token";
    var offline=StatusGuidance.FromError("Studio One 未运行，未发送控制指令",false);
    Require(offline==StatusGuidance.NoHost, "DAW offline");
    Require(StatusGuidance.FromError("未找到相符的后台绑定",true)==StatusGuidance.Listener, "resident mismatch");
    foreach(var message in new[]{"后台未启动","后台未响应或正在处理请求","后台身份已改变","后台进程已退出或权限不符"})
        Require(StatusGuidance.FromError(message,true)==StatusGuidance.Disconnected, "disconnected resident");
    Require(StatusGuidance.FromError("通道 04 尚无实时反馈，SSH 连接失败",true)==StatusGuidance.Ssh, "do not probe again after transport error");
    Require(StatusGuidance.FromError("通道 04 尚无实时反馈。",false)==StatusGuidance.Feedback, "group incomplete");
    Require(StatusGuidance.FromError("当前工程与绑定不一致",true)==StatusGuidance.Binding, "track mismatch");
    Require(StatusGuidance.FromError("StudioMute A/B 端口不完整",false)==StatusGuidance.Port, "MIDI unavailable");
    Require(StatusGuidance.FromError("SSH 连接失败",true)==StatusGuidance.Ssh, "remote transport error");
    Require(StatusGuidance.FromError("连接超时",false)!=StatusGuidance.Ssh, "local timeout");
    const string probe="PC · Studio One 6 运行中 未运行 · 未确认 MIDI 绑定 · 已安装控制核心 · MIDI 服务 Running / Automatic · ";
    Require(StatusGuidance.FromProbe(probe+"已配置 StudioMute B 收发 · Cue 跟随开启")==StatusGuidance.Feedback, "title cannot spoof mapping or host");
    Require(StatusGuidance.FromProbe(probe+"未确认 MIDI 绑定 · Cue 跟随未确认")==StatusGuidance.Mapping, "MIDI mapping");
    Require(StatusGuidance.FromProbe("PC · 未发现 Studio One · 未检测到安装版核心 · 未检测到 MIDI 服务")==StatusGuidance.NoHost, "probe host missing");
    Require(StatusGuidance.FromProbe(secret)==StatusGuidance.Feedback, "unrecognized probe");
    foreach(var hint in new[]{offline,StatusGuidance.FromError(secret,true),StatusGuidance.FromError("SSH "+secret,true)}){
        Require(hint.Draft("原有草稿")=="原有草稿", "keep pending feedback");
        foreach(var token in secret.Split(' '))Require(!hint.Draft("").Contains(token),"exclude raw diagnostics");
    }
    string core = "utc_ms=1700000000000 pid=991122 ";
    string ui = "2026-01-01T00:00:00.0+08:00 pid=991122 ";
    FeedbackReport.LogTail backend = new([
        core + "rule=12 feedback UNKNOWN",
        core + "rule=12 feedback MUTED",
        core + "rule=12 feedback LIVE",
        core + "toggle failed: feedback missing",
        core + "provision Err(" + secret + ")",
        core + secret,
        secret
    ], null);
    FeedbackReport.LogTail frontend = new([
        ui + "precise frost COMException " + secret,
        ui + "composition graph COMException " + secret,
        ui + "background setup " + secret,
        ui + "artwork upload " + secret,
        ui + "artwork other " + secret,
        ui + "save failed " + secret,
        ui + "probe ok elapsed_ms=60",
        ui + "unhandled " + secret,
        ui + "new-event " + secret
    ], null);
    string Compose(bool include, FeedbackReport.LogTail a, FeedbackReport.LogTail b) =>
        FeedbackReport.Compose("  无法切换  ", new Version(1, 2, 3), false, 26100, include, a, b);
    var text = Compose(true, backend, frontend);
    foreach (var forbidden in secret.Split(' ').Concat(["991122", "2026-01-01", "1700000000000", "rule=12"]))
        Require(!text.Contains(forbidden), "privacy: " + forbidden);
    foreach (var expected in new[]{"无法切换","1.2.3","安装版","音轨状态未知","收到音轨状态 × 2",
        "缺少 MIDI 反馈","MIDI 端口未就绪","磨砂渲染异常","背景图片处理异常 × 1","背景合成异常 × 2","绑定保存失败","界面未处理异常"})
        Require(text.Contains(expected), "missing category: " + expected);
    Require(Compose(false, backend, frontend) == Compose(false, absent, absent), "disabled logs");
    Require(text.Contains("音轨状态未知 → 收到音轨状态 → 收到音轨状态 → 缺少 MIDI 反馈"), "event order");
    var repeated = new FeedbackReport.LogTail(Enumerable.Repeat(core + "serve failed", 12).ToArray(), null);
    Require(Compose(true, repeated, absent).Split(" → ").Length == 6, "bounded event order");
    Require(!Compose(false, backend, frontend).Contains("摘要"), "disabled summary");
    Require(Compose(true, absent, absent).Contains("暂无记录"), "empty report");
    var portable = FeedbackReport.Compose("", new Version(1,2,3), true, 26100, false, absent, absent);
    Require(portable.Contains("便携版") && portable.Contains("请补充"), "empty draft");
    Console.WriteLine("PASS: startup flags, channel identity validation, atomic position merge, draft consent, atomic export, bounded log reads, category allowlist and privacy.");
}
finally
{
    File.Delete(path);
}
