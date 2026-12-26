using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace StudioMute;

sealed partial class SettingsWindow
{
    Rule? guidanceRule;
    StatusGuidance? guidance;
    long acceptFeedbackAfter;

    void ClearRuleGuidance()
    {
        guidanceRule = null;
        guidance = null;
        acceptFeedbackAfter = 0;
    }

    void ClearResolvedGuidance()
    {
        if (guidanceRule == null || states.Length != all.Count) return;
        var index = all.IndexOf(guidanceRule);
        if (index < 0 || states[index] is "LIVE" or "MUTED" or "MIXED")
        {
            // A failed check can leave a previous cache entry readable.
            // Never let that old value dismiss a failure or authorize a click.
            if (index >= 0 && Environment.TickCount64 < acceptFeedbackAfter)
            {
                states[index] = "UNKNOWN";
                return;
            }
            if (page == Desk && result.Text == guidance?.Title)
                result.Text = "已收到机架反馈，请查看当前通道状态。";
            ClearRuleGuidance();
        }
    }

    FrameworkElement GuidancePanel(Rule rule)
    {
        var panel = new StackPanel { Visibility = Visibility.Collapsed };
        StatusGuidance? displayed = null;
        refreshers.Add(() =>
        {
            var issue = guidanceRule == rule ? guidance : null;
            if (displayed == issue) return;
            displayed = issue;
            panel.Children.Clear();
            panel.Visibility = issue == null ? Visibility.Collapsed : Visibility.Visible;
            if (issue == null) return;
            var feedback = Btn("反馈此问题", () =>
            {
                if (guidanceRule != rule || guidance != issue) return;
                var hadDraft = !string.IsNullOrWhiteSpace(feedbackDraft);
                feedbackDraft = issue.Draft(feedbackDraft);
                Go(Logs);
                result.Text = hadDraft ? "已保留原有草稿，请补充本次问题。" : "已填入问题类型。请补充现象并检查预览。";
            });
            AutomationProperties.SetHelpText(feedback, "查看反馈草稿，不会自动上传。");
            panel.Children.Add(Split(Col(Text(issue.Title, 14, true), Note(issue.NextStep)), feedback));
        });
        return panel;
    }

    // Only reached from the rule's explicit status button. No retry of a
    // failed SSH request and no mute, unmute, toggle or setup command here.
    async Task CheckRuleAsync(Rule rule)
    {
        if (dirty || loadError != null || configVersion == null || !rule.enabled || !all.Contains(rule) || !Begin())
            return;
        try
        {
            while (collecting && !closing) await Task.Delay(25);
            if (closing) return;
            ClearRuleGuidance();
            RefreshBadges();
            result.Text = "正在检查已保存的通道，不会切换静音。";
            await DiagnoseRuleAsync(rule);
        }
        catch (Exception ex)
        {
            if (!closing) result.Text = "检查未完成，请稍后重试。";
            App.TraceEvent("status", "failed " + ex.GetType().Name);
        }
        finally
        {
            End();
        }
        if (!closing) await RefreshStates();
    }

    async Task DiagnoseRuleAsync(Rule rule)
    {
        var index = all.IndexOf(rule);
        var remote = !rule.host.Equals(LocalKey, StringComparison.OrdinalIgnoreCase);
        StatusGuidance? issue = null;
        string? status = null;
        bool readingConfig = true;
        try
        {
            SyncPositions();
            readingConfig = false;
            var saved = await stateReader.ReadAsync(ResolveStates, true);
            if (closing) return;
            if (saved.Length != all.Count || saved[index] == "DISABLED")
                issue = StatusGuidance.Listener;
            else
            {
                status = (await Call("status", rule)).GetString();
                if (status == "UNKNOWN") issue = StatusGuidance.Feedback;
            }
        }
        catch (Exception ex)
        {
            issue = readingConfig ? StatusGuidance.Changed : StatusGuidance.FromError(ex.Message, remote);
        }
        if (closing) return;
        if (issue == StatusGuidance.Feedback)
        {
            // Single-channel UNKNOWN and incomplete groups both reached the
            // DAW. A transport failure must not initiate another SSH login.
            try
            {
                result.Text = "正在核对 Studio One 和 MIDI 配置。";
                var details = await Call("probe", new Rule { host = rule.host });
                issue = StatusGuidance.FromProbe(details.ToString());
            }
            catch (Exception ex)
            {
                issue = StatusGuidance.FromError(ex.Message, remote);
            }
        }
        if (closing) return;
        if (issue == null && status is not ("MUTED" or "LIVE" or "MIXED"))
            issue = StatusGuidance.Unknown;
        if (issue != null)
        {
            guidanceRule = rule;
            guidance = issue;
            // Keep in sync with cached_state in core/src/rules.rs.
            acceptFeedbackAfter = Environment.TickCount64 + 3000;
            if (states.Length == all.Count && states[index] != "DISABLED") states[index] = "UNKNOWN";
        }
        result.Text = issue?.Title ?? (status switch
        {
            "MUTED" => "已确认静音。",
            "LIVE" => "已确认声音开启。",
            _ => "部分通道已静音。"
        });
        RefreshBadges();
    }
}
