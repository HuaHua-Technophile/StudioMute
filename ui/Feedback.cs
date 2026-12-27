using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace StudioMute;

sealed partial class SettingsWindow
{
    const string ProjectAddress = "https://github.com/HuaHua-Technophile/StudioMute";
    string feedbackDraft = "";
    string feedbackNotice = "";
    string? lastSubmittedPreview;
    FeedbackReport.Draft? savedFeedbackDraft;
    FeedbackReport.Draft CurrentDraft => new(feedbackDraft, includeFeedbackLogs);
    bool includeFeedbackLogs, savingFeedback, sendingFeedback;
    bool HasFeedbackDraft => CurrentDraft.IsUnsaved(savedFeedbackDraft);

    async Task OpenProject(TextBlock status)
    {
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri(ProjectAddress))) return;
        }
        catch (Exception ex) { App.Log(ex, "project browser"); }
        if (!closing && page == Logs)
        {
            status.IsTextSelectionEnabled = true;
            status.Text = "请手动打开 " + ProjectAddress;
        }
    }

    async Task SendFeedbackAsync(string content, FeedbackReport.Draft draft)
    {
        if (closing || sendingFeedback || savingFeedback || draft != CurrentDraft ||
            content == lastSubmittedPreview || !FeedbackTransport.HasText(draft.Description) ||
            !FeedbackTransport.Valid(content)) return;
        sendingFeedback = true;
        feedbackNotice = "正在发送反馈…";
        result.Text = feedbackNotice;
        FeedbackOutcome outcome;
        try
        {
            outcome = await FeedbackTransport.SendAsync(typeof(App).Assembly.GetName().Version!.ToString(3), content);
        }
        catch (Exception) { outcome = FeedbackOutcome.Failed; }
        finally { sendingFeedback = false; }
        if (closing) return;
        feedbackNotice = outcome switch
        {
            FeedbackOutcome.Sent => "已发送给作者。",
            FeedbackOutcome.Duplicate => "服务器已收到相同内容，本次未重复提交。",
            FeedbackOutcome.RateLimited => "发送过于频繁，请稍后重试。",
            FeedbackOutcome.Invalid => "服务器未接受反馈，请检查字数和链接数量。",
            FeedbackOutcome.Timeout => "发送超时，未确认是否送达。草稿已保留。",
            _ => "未确认送达。请检查网络后重试，或将草稿另存为文本。"
        };
        if (FeedbackReport.Acknowledged(outcome))
        {
            lastSubmittedPreview = content;
            savedFeedbackDraft = draft;
        }
        if (draft != CurrentDraft) feedbackNotice += " 当前编辑的内容尚未发送。";
        if (page == Logs) Render();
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
        if (savingFeedback || sendingFeedback) return;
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

    // Resize only the grid slots. Rebuilding either text box loses its caret and selection.
    static Grid FeedbackFields(TextBox description, TextBox preview)
    {
        var fields = new Grid { ColumnSpacing = 12, RowSpacing = 0 };
        fields.ColumnDefinitions.Add(new());
        fields.ColumnDefinitions.Add(new());
        fields.RowDefinitions.Add(new(){Height=GridLength.Auto});
        fields.RowDefinitions.Add(new(){Height=GridLength.Auto});
        fields.Children.Add(description);
        fields.Children.Add(preview);
        bool? wide = null;
        void Arrange(double width)
        {
            bool sideBySide = width >= 560;
            if (sideBySide == wide) return;
            wide = sideBySide;
            fields.RowSpacing = sideBySide ? 0 : 8;
            Grid.SetColumnSpan(description, sideBySide ? 1 : 2);
            Grid.SetColumnSpan(preview, sideBySide ? 1 : 2);
            Grid.SetColumn(preview, sideBySide ? 1 : 0);
            Grid.SetRow(preview, sideBySide ? 0 : 1);
            description.MinHeight = sideBySide ? 148 : 84;
            preview.MinHeight = sideBySide ? 148 : 112;
        }
        Arrange(0);
        fields.SizeChanged += (_,args) => Arrange(args.NewSize.Width);
        return fields;
    }

    bool backendLogExpanded,frontendLogExpanded;
    void BuildFeedback()
    {
        result.Text = feedbackNotice.Length == 0
            ? "反馈草稿仅在本窗口保留。可另存为文本，稍后提交。" : feedbackNotice;
        var core = FeedbackReport.ReadTail(Path.Combine(Path.GetTempPath(), "StudioMute-core.log"));
        var ui = FeedbackReport.ReadTail(Path.Combine(Path.GetTempPath(), "StudioMute-ui.log"));
        var preview = new TextBox
        {
            Header = "反馈预览", IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 190
        };
        var description = new TextBox
        {
            Header = "问题或建议", PlaceholderText = "请写下操作步骤、预期效果和实际情况。",
            Text = feedbackDraft, MaxLength = FeedbackTransport.Limit * 2, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 190
        };
        var counter = Note("");
        var send = ActionLabel(Btn("发送给作者", () => _ = SendFeedbackAsync(preview.Text, CurrentDraft), true),"\uE724");
        var copy = ActionLabel(Btn("仅复制", () => CopyFeedback(preview.Text, result)),"\uE8C8");
        var export = ActionLabel(Btn("另存为文本…", () => SaveFeedback(preview.Text, CurrentDraft)),"\uE792");
        void Update()
        {
            preview.Text = FeedbackReport.Compose(feedbackDraft, typeof(App).Assembly.GetName().Version!,
                Portable, Environment.OSVersion.Version.Build, includeFeedbackLogs, core, ui);
            var count = FeedbackTransport.Count(preview.Text);
            var hint = !FeedbackTransport.HasText(feedbackDraft) ? "请填写问题或建议。"
                : count > FeedbackTransport.Limit ? "请缩短正文或取消附加日志。"
                : !FeedbackTransport.Valid(preview.Text) ? "最多填写 3 个链接，请移除无效字符。"
                : lastSubmittedPreview == preview.Text ? "相同内容已提交。"
                : "";
            counter.Text = $"{count} / {FeedbackTransport.Limit} 字  {hint}";
            send.IsEnabled = hint.Length == 0 && !sendingFeedback;
            export.IsEnabled = !sendingFeedback;
        }
        description.TextChanged += (_, _) =>
        {
            if (feedbackDraft == description.Text) return;
            feedbackDraft = description.Text;
            feedbackNotice = "";
            result.Text = "请核对预览内容。手动填写的信息将原样保留。";
            Update();
        };
        var attach = Check("附上脱敏日志摘要", includeFeedbackLogs, enabled =>
        {
            includeFeedbackLogs = enabled;
            feedbackNotice = "";
            result.Text = enabled ? "已在预览中附上脱敏日志摘要。" : "已从预览中移除日志摘要。";
            Update();
        });
        Update();
        send.Click += (_, _) => Update();
        var refresh = Btn("刷新日志", Render);
        refresh.Content = Icon("\uE72C", 15);
        refresh.Width = refresh.Height = 32;
        refresh.Padding = new Thickness(0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(refresh,"刷新日志");
        ToolTipService.SetToolTip(refresh,"刷新日志和摘要");
        const string summary = "摘要只含事件计数与最近的事件顺序，省略设备名、工程、音轨名和日志原文。";
        ToolTipService.SetToolTip(attach, summary);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(attach, summary);
        var heading = InlineSection("向作者反馈", Note("正文按原文发送，仅日志摘要脱敏。发送前请检查预览。"), "\uE939");
        area.Children.Add(PageBar(DetailActions(heading, attach),
            FeedbackFields(description, preview),
            DetailActions(counter, Row(copy, export, send),620)));
        AddReportingSettings();

        Expander LogView(string title, string name, FeedbackReport.LogTail snapshot,bool expanded,Action<bool> store)
        {
            var view = Text(string.Join(Environment.NewLine, snapshot.Lines.Reverse()), 12);
            view.FontFamily = new FontFamily("Consolas");
            view.IsTextSelectionEnabled = true;
            var expander=new Expander
            {
                Header=Row(Icon("\uE9F9",14),Text(title,14,true),Note(snapshot.Lines.Length==0?snapshot.Notice??"无记录":$"{snapshot.Lines.Length} 行")),
                IsExpanded=expanded,
                HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Content=new ScrollViewer{MaxHeight=230,Content=view}
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(expander,title);
            ToolTipService.SetToolTip(expander,name+" · 最近日志");
            expander.Expanding+=(_,_)=>store(true);
            expander.Collapsed+=(_,_)=>store(false);
            return expander;
        }
        var backend = LogView("后台日志", "StudioMute-core.log", core,backendLogExpanded,v=>backendLogExpanded=v);
        var frontend = LogView("界面日志", "StudioMute-ui.log", ui,frontendLogExpanded,v=>frontendLogExpanded=v);
        var logs = FormColumns(300, backend, frontend);
        // Expanding one log must not move the other header down.
        backend.VerticalAlignment = frontend.VerticalAlignment = VerticalAlignment.Top;
        area.Children.Add(PageBar(Split(InlineSection("运行日志", Note("原始日志仅供本机排查，按时间倒序显示。"), "\uE9F9"), refresh), logs));
    }
}
