using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudioMute;

sealed partial class SettingsWindow
{
    readonly CancellationTokenSource reportLifetime = new();
    string reportStatus = "";
    TextBlock? reportLabel;

    void AddReportingSettings()
    {
        var enabled = Check("自动上报脱敏错误", ErrorDelivery.Enabled(Folder), value =>
        {
            try
            {
                if(!value)reportLifetime.Cancel();
                ErrorDelivery.SetEnabled(Folder, value);
                renderFailureRecorded=false;
                reportStatus = value ? "已开启，仅上报之后发生的错误。" : "已关闭，待发送的错误报告已清除。";
            }
            catch (Exception)
            {
                reportStatus = "设置未能完整保存，请检查配置目录的写入权限。";
            }
            Render();
        });
        reportLabel=Note(reportStatus);
        reportLabel.Visibility=reportStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        area.Children.Add(Card("错误报告", "\uE9D9", enabled,
            Note("默认开启。下次打开设置时，向 pc.hua31.com 发送错误类别、软件版本、安装类型和 Windows 版本。不会自动发送反馈草稿、原始日志、设备名、路径或音频。"),
            Note("关闭会清除待发送报告。已发送的报告无法撤回。"),reportLabel));
    }

    bool renderFailureRecorded;
    void RecordRenderFailure()
    {
        if (renderFailureRecorded || closing || !ErrorDelivery.Enabled(Folder)) return;
        renderFailureRecorded=true;
        ErrorDelivery.Record(Folder,"ui-render");
    }

    async void SubmitPendingErrors()
    {
        try
        {
            var resultCode = await Task.Run(() => ErrorDelivery.Drain(Folder, Portable,
                FeedbackTransport.SendAsync, reportLifetime.Token));
            if (closing || resultCode == null || !ErrorDelivery.Enabled(Folder)) return;
            reportStatus = resultCode switch
            {
                FeedbackOutcome.Sent => "上次错误报告已发送。",
                FeedbackOutcome.Duplicate => "服务器已收到相同的错误报告。",
                _ => "上次报告发送失败。至少一小时后重新打开设置时再试。"
            };
            if (page == Logs && reportLabel != null)
            {
                reportLabel.Text=reportStatus;
                reportLabel.Visibility=Visibility.Visible;
            }
        }
        catch(Exception ex){App.TraceEvent("error report",ex.GetType().Name);}
    }
}
