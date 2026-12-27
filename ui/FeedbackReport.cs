using System.Text;

namespace StudioMute;

// Share event categories only. Neither the raw lines nor tokens from them may
// be interpolated into the report, even if a future logger starts printing PII.
internal static class FeedbackReport
{
    internal static bool Acknowledged(FeedbackOutcome outcome) =>
        outcome is FeedbackOutcome.Sent or FeedbackOutcome.Duplicate;
    internal const int MaxBytes = 64 * 1024;
    internal const int MaxLines = 50;
    internal sealed record LogTail(string[] Lines, string? Notice);
    internal readonly record struct Draft(string Description, bool IncludeLogs)
    {
        internal bool IsUnsaved(Draft? saved) =>
            !string.IsNullOrWhiteSpace(Description) && this != saved;
    }

    // Complete all writes before replacing a selected file. If the target was
    // originally absent, a competing writer must not be overwritten.
    internal static void Export(string path, string report)
    {
        var original = new FileInfo(path);
        bool existed = original.Exists;
        var temp = Path.Combine(original.DirectoryName!, $".StudioMute-feedback-{Guid.NewGuid():N}.tmp");
        bool owned = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                stream.Write(Encoding.UTF8.GetBytes(report));
                stream.Flush(true);
            }
            if (existed)
            {
                var current = new FileInfo(path);
                if (!current.Exists || original.Length != current.Length ||
                    original.LastWriteTimeUtc != current.LastWriteTimeUtc)
                    throw new IOException("目标文件已更改，请重新选择。");
                File.Replace(temp, path, null);
            }
            else File.Move(temp, path);
            owned = false;
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal static LogTail ReadTail(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var end = file.Length;
            var start = Math.Max(0, end - MaxBytes);
            file.Position = Math.Max(0, start - 1);
            bool partial = start > 0 && file.ReadByte() != '\n';
            var bytes = new byte[(int)(end - start)];
            int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            var content = Encoding.UTF8.GetString(bytes, 0, count);
            // A byte offset can land inside a UTF-8 sequence or a partial record.
            if (partial)
            {
                int boundary = content.IndexOf('\n');
                if (boundary < 0) return new([], "单条日志过长，已跳过");
                content = content[(boundary + 1)..];
            }
            var lines = content.TrimStart('\uFEFF').Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var recent = lines.TakeLast(MaxLines).ToArray();
            string? notice = recent.Length == 0 ? "暂无记录" :
                start > 0 || lines.Length > MaxLines ? "仅取最近记录" : null;
            return new(recent, notice);
        }
        catch (FileNotFoundException) { return new([], "暂无记录"); }
        catch (DirectoryNotFoundException) { return new([], "暂无记录"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new([], "日志暂时无法读取");
        }
    }

    static string? Event(string line, bool core)
    {
        if (line.Length > 2048) return null;
        var fields = line.Split(' ', 7, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 4 || !fields[1].StartsWith("pid=", StringComparison.Ordinal)) return null;
        if (core)
        {
            if (!fields[0].StartsWith("utc_ms=", StringComparison.Ordinal)) return null;
            return fields[2..] switch
            {
                ["serve" or "idle" or "demo", "start"] => "后台启动",
                ["serve" or "idle" or "demo", "exited"] => "后台退出",
                ["serve" or "idle" or "demo", "failed"] => "后台启动或运行失败",
                ["provision", "ready" or "Ok(\"READY\")"] => "MIDI 端口就绪",
                ["provision", ..] => "MIDI 端口未就绪",
                ["overlay", ..] => "浮窗异常",
                [_, "feedback", "UNKNOWN"] => "音轨状态未知",
                [_, "feedback", "LIVE" or "MUTED" or "MIXED"] => "收到音轨状态",
                [_, "failed:", "feedback", "missing"] => "缺少 MIDI 反馈",
                [_, "failed:", "device", "busy"] => "设备忙",
                [_, "failed:", ..] => "控制失败",
                _ => null
            };
        }
        return fields[2..] switch
        {
            ["UI", "ready"] => "设置窗口打开",
            ["UI", "closed"] => "设置窗口关闭",
            ["unhandled", ..] => "界面未处理异常",
            ["precise" or "adjacent" or "glass" or "frost" or "desktop", ..] => "磨砂渲染异常",
            ["artwork", "frame" or "upload" or "release", ..] => "背景图片处理异常",
            ["composition", "graph", ..] or ["background", "setup", ..] or
            ["transparent", "setup" or "detach" or "reset", ..] or ["material", "notification", ..] => "背景合成异常",
            ["preferences", ..] => "偏好保存失败",
            ["startup", "timeout", ..] => "自启设置超时",
            [_, "timeout"] => "命令超时",
            ["probe" or "discover" or "hosts", "failed", ..] => "设备探测失败",
            ["tracks", "failed", ..] => "音轨读取失败",
            ["save", "failed", ..] => "绑定保存失败",
            ["ensure", "failed", ..] => "后台连接失败",
            [_, "failed", ..] => "命令失败",
            [_, "ok", ..] => "命令成功",
            _ => null
        };
    }

    static string Summary(LogTail log, bool core)
    {
        if (log.Lines.Length == 0) return log.Notice ?? "暂无记录";
        var events = log.Lines.Select(line => Event(line, core)).OfType<string>().ToArray();
        var counts = events.GroupBy(item => item).Select(group => $"{group.Key} × {group.Count()}");
        var result = string.Join("，", counts);
        if (result.Length == 0) return "没有可归类的事件";
        var recent = events.Where(e => e is not ("命令成功" or "设置窗口打开" or "设置窗口关闭"))
            .TakeLast(6).ToArray();
        return recent.Length == 0 ? result :
            result + Environment.NewLine + "近期事件（从早到晚） · " + string.Join(" → ", recent);
    }

    internal static string Compose(string description, Version version, bool portable, int build,
        bool includeLogs, LogTail core, LogTail ui)
    {
        var report = new StringBuilder()
            .AppendLine(description.Trim().Length == 0 ? "请补充操作步骤、预期和实际结果。" : description.Trim())
            .AppendLine()
            .AppendLine($"StudioMute {version.ToString(3)} · {(portable ? "便携版" : "安装版")} · Windows x64 {build}");
        if (includeLogs)
        {
            report.AppendLine($"脱敏日志摘要（每份最多 {MaxLines} 行）")
                .AppendLine($"后台 · {Summary(core, true)}")
                .AppendLine($"界面 · {Summary(ui, false)}");
        }
        return report.ToString().TrimEnd();
    }
}
