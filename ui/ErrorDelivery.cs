using System.Text;

namespace StudioMute;

// Crash handlers write only a small, closed vocabulary. No network or log
// parsing is allowed there. The next Settings process owns delivery.
internal static class ErrorDelivery
{
    const string OptOut = "reporting.disabled";
    static readonly string[] Pending = ["ui-error.pending", "core-error.pending"];
    static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    public static bool Enabled(string folder)
    {
        try { _ = File.GetAttributes(Path.Combine(folder, OptOut)); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception) { return false; }
    }

    public static void SetEnabled(string folder, bool enabled)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, OptOut);
        if (!enabled && Enabled(folder))
        {
            using var marker = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        // Never send an older pending report upon opting back in.
        foreach (string file in Pending) File.Delete(Path.Combine(folder, file));
        if (enabled) File.Delete(path);
        if (Enabled(folder) != enabled) throw new IOException();
    }

    internal static string VersionText =>
        typeof(ErrorDelivery).Assembly.GetName().Version!.ToString(3);

    internal static string Category(Exception? error) => error switch {
        System.Runtime.InteropServices.COMException => "ui-com",
        UnauthorizedAccessException => "ui-access",
        IOException => "ui-io",
        OutOfMemoryException => "ui-memory",
        NullReferenceException => "ui-null",
        InvalidOperationException => "ui-state",
        _ => "ui-crash"
    };

    public static void Record(string folder, string category)
    {
        string? temp = null;
        try
        {
            if (!Enabled(folder) || Describe(VersionText+"|"+category,false)==null) return;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, Pending[0]);
            var next = Path.Combine(folder, $".error-{Guid.NewGuid():N}.tmp");
            using (var f = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temp = next;
                f.Write(Encoding.ASCII.GetBytes(VersionText + "|" + category));
            }
            if (!Enabled(folder)) return;
            File.Move(next, path, true);
            temp = null;
            if (!Enabled(folder)) File.Delete(path);
        }
        catch (Exception) { /* Failure reporting cannot replace the original exception. */ }
        finally { if (temp != null) try { File.Delete(temp); } catch (Exception) {} }
    }

    // Do not treat even a local marker as trusted text. Reconstruct the
    // message from fixed strings and canonical three-part version numbers.
    internal static string? Describe(string marker, bool core)
    {
        var parts = marker.Split('|');
        if (parts.Length != 2 || !Version.TryParse(parts[0], out var version) ||
            version.Build < 0 || version.ToString(3) != parts[0]) return null;
        string? code = (core,parts[1]) switch
        {
            (true,"core-panic") => "核心异常终止",
            (true,"core-failure") => "后台运行失败",
            (false,"ui-crash") => "设置窗口发生未处理异常",
            (false,"ui-com") => "设置窗口 · 系统组件异常",
            (false,"ui-access") => "设置窗口 · 访问权限异常",
            (false,"ui-io") => "设置窗口 · 文件读写异常",
            (false,"ui-memory") => "设置窗口 · 内存不足",
            (false,"ui-null") => "设置窗口 · 空引用异常",
            (false,"ui-state") => "设置窗口 · 操作状态异常",
            (false,"ui-render") => "精确磨砂多次重试失败",
            _ => null
        };
        return code == null ? null : $"{code} · {version.ToString(3)}";
    }

    public static async Task<FeedbackOutcome?> Drain(string folder, bool portable,
        Func<string,string,CancellationToken,Task<FeedbackOutcome>> send, CancellationToken cancel)
    {
        if (!Enabled(folder) || cancel.IsCancellationRequested ||
            !Pending.Any(file => File.Exists(Path.Combine(folder, file)))) return null;
        // Serialize simultaneous windows. A report for the same category
        // recorded during an upload is retained if its timestamp changed.
        var gatePath = Path.Combine(folder, "reporting.lock");
        if (new FileInfo(gatePath).LinkTarget != null) return null;
        using var gate = new FileStream(gatePath,
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (gate.Length != 0 && (gate.Length != 1 || gate.ReadByte() != 1)) return null;
        var batch = new List<(string Path, DateTime Time, string Description)>();
        var now = DateTime.UtcNow;
        foreach (var name in Pending)
        {
            var file = new FileInfo(Path.Combine(folder, name));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var time = file.LastWriteTimeUtc;
            string? description = null;
            if (time <= now && now-time <= Retention && file.Length is >0 and <=96)
            {
                using var input = file.OpenRead();
                var data = new byte[97];
                int length = input.ReadAtLeast(data, data.Length, false);
                if(length < data.Length) description = Describe(Encoding.ASCII.GetString(data,0,length), name == Pending[1]);
            }
            if (description == null) { File.Delete(file.FullName); continue; }
            batch.Add((file.FullName,time,description));
        }
        if (batch.Count == 0 || !Enabled(folder) || cancel.IsCancellationRequested) return null;
        var last = File.GetLastWriteTimeUtc(gate.Name);
        if (gate.Length != 0 && last <= now && now-last < TimeSpan.FromHours(1)) return null;
        gate.Position=0;
        gate.WriteByte(1);
        gate.Flush(true);
        var body = "[自动错误报告] Windows x64 " + Environment.OSVersion.Version.Build +
            (portable ? " · 便携版" : " · 安装版") + "\n" +
            string.Join("\n", batch.Select(item => item.Description));
        if (!Enabled(folder) || cancel.IsCancellationRequested) return null;
        var outcome = await send(VersionText, body, cancel).ConfigureAwait(false);
        if (outcome is FeedbackOutcome.Sent or FeedbackOutcome.Duplicate)
            foreach(var item in batch)
                if(File.GetLastWriteTimeUtc(item.Path)==item.Time) File.Delete(item.Path);
        return outcome;
    }
}
