using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace StudioMute;

sealed partial class SettingsWindow
{
    const string ProjectAddress = "https://github.com/HuaHua-Technophile/StudioMute";
    const string IssueAddress = ProjectAddress + "/issues/new";
    string feedbackDraft = "";
    FeedbackReport.Draft? savedFeedbackDraft;
    FeedbackReport.Draft CurrentDraft => new(feedbackDraft, includeFeedbackLogs);
    bool includeFeedbackLogs = true, savingFeedback;
    bool HasFeedbackDraft => CurrentDraft.IsUnsaved(savedFeedbackDraft);

    async Task OpenProject(bool issue, TextBlock status)
    {
        // Only a constant URL leaves the process. Never pass report data to a browser.
        var url = issue ? IssueAddress : ProjectAddress;
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri(url)))
            {
                if (issue && !closing && page == Logs)
                    status.Text = "已复制。请在 GitHub 填写标题，粘贴正文，检查后提交。";
                return;
            }
        }
        catch (Exception ex) { App.Log(ex, "feedback browser"); }
        if (!closing && page == (issue ? Logs : About))
        {
            status.IsTextSelectionEnabled = true;
            status.Text = (issue ? "反馈已复制。" : "") + "请手动打开 " + url;
        }
    }

    static bool CopyFeedback(string report, TextBlock status)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(report);
            var options = new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false };
            if (!Clipboard.SetContentWithOptions(data, options)) throw new IOException();
            Clipboard.Flush();
            status.Text = "反馈已复制到剪贴板，尚未提交。";
            return true;
        }
        catch (Exception ex)
        {
            App.Log(ex, "feedback clipboard");
            status.Text = "剪贴板暂不可用。可手动复制预览文字或另存为文本。";
            return false;
        }
    }

    async void SaveFeedback(string report, FeedbackReport.Draft draft)
    {
        if (savingFeedback) return;
        savingFeedback = true;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = "StudioMute-feedback",
                DefaultFileExtension = ".txt"
            };
            picker.FileTypeChoices.Add("文本文件", new List<string> { ".txt" });
            var selected = await picker.PickSaveFileAsync();
            if (closing || selected == null) return;
            if (!string.Equals(Path.GetExtension(selected.Path), ".txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException();
            var path = selected.Path;
            await Task.Run(() => FeedbackReport.Export(path, report));
            savedFeedbackDraft = draft;
            if (!closing && page == Logs) result.Text = draft == CurrentDraft
                ? "已将预览内容保存为文本，尚未提交。"
                : "已导出先前的预览，当前草稿仍有修改。";
        }
        catch (Exception ex)
        {
            App.Log(ex, "feedback export");
            if (!closing && page == Logs) result.Text = "保存失败。请选择可写入的位置和 .txt 文件名，或复制反馈。";
        }
        finally { savingFeedback = false; }
    }

    void BuildFeedback()
    {
        result.Text = "反馈草稿仅在本窗口保留。可另存为文本，稍后提交。";
        var core = FeedbackReport.ReadTail(Path.Combine(Path.GetTempPath(), "StudioMute-core.log"));
        var ui = FeedbackReport.ReadTail(Path.Combine(Path.GetTempPath(), "StudioMute-ui.log"));
        var preview = new TextBox
        {
            Header = "反馈预览", IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 104, MaxHeight = 180
        };
        var description = new TextBox
        {
            Header = "问题或建议", PlaceholderText = "请写下操作步骤、预期效果和实际情况。",
            Text = feedbackDraft, MaxLength = 2000, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 68, MaxHeight = 135
        };
        void Update()
        {
            preview.Text = FeedbackReport.Compose(feedbackDraft, typeof(App).Assembly.GetName().Version!,
                Portable, Environment.OSVersion.Version.Build, includeFeedbackLogs, core, ui);
        }
        description.TextChanged += (_, _) =>
        {
            if (feedbackDraft == description.Text) return;
            feedbackDraft = description.Text;
            result.Text = "请核对预览内容。手动填写的信息将原样保留。";
            Update();
        };
        var attach = Check("附上脱敏日志摘要", includeFeedbackLogs, enabled =>
        {
            includeFeedbackLogs = enabled;
            result.Text = enabled ? "已在预览中附上脱敏日志摘要。" : "已从预览中移除日志摘要。";
            Update();
        });
        Update();
        var open = Btn("复制并打开 GitHub", () =>
        {
            if (CopyFeedback(preview.Text, result)) _ = OpenProject(true, result);
        }, true);
        var copy = Btn("仅复制", () => CopyFeedback(preview.Text, result));
        var export = Btn("另存为文本…", () => SaveFeedback(preview.Text, CurrentDraft));
        area.Children.Add(Card("向作者反馈", "\uE939",
            Note("GitHub Issues 公开可见。请勿填写账号、密钥或私人路径。复制后请在网页粘贴并确认提交。"),
            description, Split(attach, Btn("刷新日志", Render)),
            Note("摘要只含事件计数与最近的事件顺序，省略设备名、工程、音轨名和日志原文。"),
            preview, Row(open, copy, export)));

        void AddLog(string title, string name, FeedbackReport.LogTail snapshot)
        {
            var view = Text(string.Join(Environment.NewLine, snapshot.Lines.Reverse()), 12);
            view.FontFamily = new FontFamily("Consolas");
            view.IsTextSelectionEnabled = true;
            var location = Note(Path.Combine(Path.GetTempPath(), name));
            location.IsTextSelectionEnabled = true;
            area.Children.Add(new Expander
            {
                Header = title + "   ·   " + (snapshot.Lines.Length == 0 ? snapshot.Notice : $"最近 {snapshot.Lines.Length} 行"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = Col(location, new ScrollViewer { MaxHeight = 230, Content = view })
            });
        }
        area.Children.Add(Note("原始日志仅供本机排查，按时间倒序显示。"));
        AddLog("后台日志", "StudioMute-core.log", core);
        AddLog("界面日志", "StudioMute-ui.log", ui);
    }
}
