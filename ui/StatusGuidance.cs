namespace StudioMute;

// Raw diagnostic messages can contain device or project names. Only these
// fixed categories may cross from diagnostics into a public feedback draft.
internal sealed record StatusGuidance(string Title, string NextStep)
{
    internal static readonly StatusGuidance Listener = new("后台尚未载入绑定",
        "点击「重新应用」载入已保存的绑定，再检查状态。");
    internal static readonly StatusGuidance Disconnected = new("后台连接未确认",
        "请稍后再检查。若仍未连接，请重新打开设置，确认使用同一个安装目录。");
    internal static readonly StatusGuidance Changed = new("当前绑定与已保存的设置不一致",
        "请重新读取绑定，核对已保存的目标。");
    internal static readonly StatusGuidance NoHost = new("Studio One 未运行",
        "在机架电脑上打开 Studio One 和目标工程，再检查状态。");
    internal static readonly StatusGuidance Binding = new("当前工程或通道需要核对",
        "请切回原工程。若已重排通道，请先保存工程，再点「编辑控制规则」→「更改通道」。");
    internal static readonly StatusGuidance Port = new("MIDI 端口需要检查",
        "在机架电脑的设备设置中检查端口，确认 StudioMute A 和 B 均可用。");
    internal static readonly StatusGuidance Mapping = new("未确认 StudioMute B 收发",
        "在 Studio One 的外部设备中，核对 nanoKONTROL 2 的接收和发送端口是否都为 StudioMute B。");
    internal static readonly StatusGuidance Feedback = new("未收到完整的通道反馈",
        "核对 Studio One 中的静音按钮和控制器分组，再检查状态。");
    internal static readonly StatusGuidance Ssh = new("远程连接未确认",
        "核对机架电脑的地址、SSH 授权和控制核心，稍后再检查状态。");
    internal static readonly StatusGuidance Unknown = new("无法确认静音状态",
        "请先在机架中核对声音和连接。切换静音可能会开启声音。");

    internal static StatusGuidance FromError(string message, bool remote)
    {
        if (message.Contains("Studio One 未运行")) return NoHost;
        if (message.Contains("只运行一个 Studio One"))
            return new("检测到多个 Studio One 实例", "确认使用的工程，保留一个 Studio One 实例后再检查。");
        if (message.Contains("磁盘绑定") || message.Contains("磁盘规则") || message.Contains("目标已变化")) return Changed;
        if (message.Contains("后台未") || message.Contains("后台进程") || message.Contains("后台身份") ||
            message.Contains("后台响应") || message.Contains("客户端与后台")) return Disconnected;
        if (message.Contains("后台绑定") || message.Contains("后台规则") || message.Contains("保存并启用规则") || message.Contains("保存并启用控制")) return Listener;
        if (remote && (message.Contains("SSH") || message.Contains("连接超时") || message.Contains("机架端响应"))) return Ssh;
        if (message.Contains("MIDI 端口") || message.Contains("StudioMute A/B")) return Port;
        if (message.Contains("机架电脑登录用户的桌面"))
            return new("未确认机架窗口", "在机架电脑桌面启动 StudioMute 后台并打开目标工程。");
        if (message.Contains("工程") || message.Contains("分组") || message.Contains("重新绑定")) return Binding;
        if (message.StartsWith("通道 ", StringComparison.Ordinal) && message.Contains("尚无实时反馈")) return Feedback;
        return Unknown;
    }

    internal static StatusGuidance FromProbe(string probe)
    {
        // The song title can include separators and words like 未运行.
        // Inspect only the DAW prefix and the trailing, fixed probe fields.
        var parts = probe.Split(" · ");
        if (parts.Length < 4) return Feedback;
        var host = parts[1];
        if (host == "未发现 Studio One" || host.EndsWith(" 已安装，未运行", StringComparison.Ordinal))
            return NoHost;
        if (parts[^1] is not ("Cue 跟随开启" or "Cue 跟随未确认")) return Feedback;
        if (parts[^3] == "未检测到 MIDI 服务" || parts[^3].StartsWith("MIDI 服务 Stopped /", StringComparison.Ordinal))
            return Port;
        return parts[^2] == "未确认 MIDI 绑定" ? Mapping : Feedback;
    }

    internal string Draft(string existing) => string.IsNullOrWhiteSpace(existing)
        ? $"在控制面板点击「检查状态」后，提示「{Title}」。\r\n"
        : existing;
}
