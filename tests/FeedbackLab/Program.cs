using StudioMute;

static void Require(bool valid, string reason)
{
    if (!valid) throw new InvalidOperationException(reason);
}

string path = Path.Combine(Path.GetTempPath(), $"StudioMute-feedback-{Guid.NewGuid():N}.log");
try
{
    var absent = FeedbackReport.ReadTail(path);
    Require(absent.Lines.Length == 0 && absent.Notice == "暂无记录", "absent");
    File.WriteAllText(path, "");
    Require(FeedbackReport.ReadTail(path).Notice == "暂无记录", "empty");
    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Require(FeedbackReport.ReadTail(path).Notice == "日志暂时无法读取", "locked");

    File.WriteAllText(path, new string('字', FeedbackReport.MaxBytes));
    var longLine = FeedbackReport.ReadTail(path);
    Require(longLine.Lines.Length == 0 && longLine.Notice!.Contains("过长"), "single huge line");
    File.AppendAllLines(path, Enumerable.Range(0, 101).Select(i => $"line-{i}"));
    var tail = FeedbackReport.ReadTail(path);
    Require(tail.Lines.Length == 50 && tail.Lines[0] == "line-51" && tail.Lines[^1] == "line-100", "tail");
    string secret = @"C:\Users\Private\demo.song 192.0.2.1 ssh.example.test F8 private_token";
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
        "缺少 MIDI 反馈","MIDI 端口未就绪","磨砂渲染异常","规则保存失败","界面未处理异常"})
        Require(text.Contains(expected), "missing category: " + expected);
    Require(Compose(false, backend, frontend) == Compose(false, absent, absent), "disabled logs");
    Require(text.Contains("音轨状态未知 → 收到音轨状态 → 收到音轨状态 → 缺少 MIDI 反馈"), "event order");
    var repeated = new FeedbackReport.LogTail(Enumerable.Repeat(core + "serve failed", 12).ToArray(), null);
    Require(Compose(true, repeated, absent).Split(" → ").Length == 6, "bounded event order");
    Require(!Compose(false, backend, frontend).Contains("摘要"), "disabled summary");
    Require(Compose(true, absent, absent).Contains("暂无记录"), "empty report");
    var portable = FeedbackReport.Compose("", new Version(1,2,3), true, 26100, false, absent, absent);
    Require(portable.Contains("便携版") && portable.Contains("请补充"), "empty draft");
    Console.WriteLine("PASS: bounded log reads, missing/locked/oversized logs, category allowlist, privacy and opt-out.");
}
finally
{
    File.Delete(path);
}
