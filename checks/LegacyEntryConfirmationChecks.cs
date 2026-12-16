using System.Text.Json;
using DreamAssistant.Core;

public static class LegacyEntryConfirmationChecks
{
    private const string Baseline = "公开界面已准备\r\n";
    private static readonly GameAccountIdentity Account = new(LegacyUiProjection.ProviderId, "123", "公开昵称");
    private static readonly GameSaveKey Target = new(LegacyUiProjection.ProviderId, "123",
        LegacyUiProjection.ContextNamespace + "synthetic-context", LegacyUiProjection.OpaqueSaveNamespace + "synthetic-save");
    private static string Marker => LegacyEntryConfirmation.SuccessMarker;
    private static string TimedMarker(string seconds = "1.234") => LegacyEntryConfirmation.TimedSuccessPrefix + seconds + "秒";

    public static void Run(Action<string, Action> check)
    {
        check("legacy_entry_new_complete_exact_marker_confirms", () =>
        {
            using var tracker = Start();
            Require(Observe(tracker, Baseline + Marker + "\r\n").Confirmed);
            Require(Observe(tracker, Baseline + Marker + "\r\n普通进度\r\n").Confirmed);
        });
        check("legacy_entry_audited_timed_template_confirms", () =>
        {
            foreach (string seconds in new[] { "0", "1", "12345", "0.001", "1.234", "12345.6789" })
            {
                using var tracker = Start();
                Require(Observe(tracker, Baseline + TimedMarker(seconds) + "\r\n").Confirmed);
            }
            using var padded = Start();
            Require(Observe(padded, Baseline + " \t" + TimedMarker() + "\t \n").Confirmed);
        });
        check("legacy_entry_timed_template_requires_exact_affixes_and_ascii_decimal", () =>
        {
            string prefix = LegacyEntryConfirmation.TimedSuccessPrefix;
            foreach (string rejected in new[]
            {
                prefix + "秒", prefix + "-1秒", prefix + "+1秒", prefix + ".5秒", prefix + "1.秒",
                prefix + "1.2.3秒", prefix + "1,2秒", prefix + "1e2秒", prefix + "NaN秒", prefix + "Infinity秒",
                prefix + "１２秒", prefix + " 1秒", prefix + "1 秒", prefix + "1毫秒", prefix + "1秒但未进入",
                "日志：" + TimedMarker(), Marker + " 耗时:1秒", Marker + "   耗时:1秒", Marker + "  耗时：1秒",
                Marker + "  耗时:1s", Marker + "  耗时:1秒任意后缀"
            })
            {
                using var tracker = Start();
                Require(!Observe(tracker, Baseline + rejected + "\n").Confirmed);
            }
        });
        check("legacy_entry_historical_timed_success_is_not_fresh", () =>
        {
            string old = Baseline + TimedMarker() + "\n";
            using var tracker = Start(old);
            Require(!Observe(tracker, old).Confirmed && tracker.Snapshot.BaselineMarkers == 1);
            Require(!Observe(tracker, old + "普通进度\n").Confirmed);
        });
        check("legacy_entry_timed_template_requires_complete_line_and_counts_crlf_once", () =>
        {
            using var tracker = Start();
            Require(!Observe(tracker, Baseline + TimedMarker()).Confirmed);
            Require(Observe(tracker, Baseline + TimedMarker() + "\r").Confirmed);
            Require(Observe(tracker, Baseline + TimedMarker() + "\r\n").Confirmed);
            Require(tracker.Snapshot.NewMarkers == 1);
            using var partialBaseline = Start(Baseline + TimedMarker()[..^1]);
            Require(Observe(partialBaseline, Baseline + TimedMarker() + "\n").Reason == LegacyEntryConfirmationReason.BaselinePartialMarker);
        });
        check("legacy_entry_historical_or_unchanged_marker_never_confirms", () =>
        {
            string old = Baseline + Marker + "\r\n";
            using var tracker = Start(old);
            Require(!Observe(tracker, old).Confirmed && tracker.Snapshot.BaselineMarkers == 1);
            Require(!Observe(tracker, old + "普通进度\r\n").Confirmed);
        });
        check("legacy_entry_substrings_and_unfinished_success_never_confirm", () =>
        {
            using var tracker = Start();
            Require(!Observe(tracker, Baseline + Marker).Confirmed);
            Require(!Observe(tracker, Baseline + Marker + "但未进入\r\n").Confirmed);
            Require(!Observe(tracker, Baseline + Marker + "但未进入\r\n日志：" + Marker + "\r\n").Confirmed);
        });
        check("legacy_entry_marker_completed_after_start_is_once_only", () =>
        {
            using var tracker = Start();
            Require(!Observe(tracker, Baseline + Marker[..^1]).Confirmed);
            Require(!Observe(tracker, Baseline + Marker).Confirmed);
            Require(Observe(tracker, Baseline + Marker + "\r").Confirmed);
            Require(Observe(tracker, Baseline + Marker + "\r\n").Confirmed);
            Require(tracker.Snapshot.NewMarkers == 1);
        });
        check("legacy_entry_incomplete_marker_from_baseline_is_ambiguous", () =>
        {
            using var tracker = Start(Baseline + Marker[..^1]);
            var result = Observe(tracker, Baseline + Marker + "\r\n");
            Require(result.Status == LegacyEntryConfirmationStatus.Unknown
                && result.Reason == LegacyEntryConfirmationReason.BaselinePartialMarker);
        });
        check("legacy_entry_crlf_extension_of_old_line_is_not_new_event", () =>
        {
            string baseline = Baseline + Marker + "\r";
            using var tracker = Start(baseline);
            var result = Observe(tracker, baseline + "\n");
            Require(result.Status == LegacyEntryConfirmationStatus.Pending && result.NewMarkers == 0);
        });
        check("legacy_entry_initially_unselected_waits_for_exact_target", () =>
        {
            using var tracker = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(tracker.Snapshot.Status == LegacyEntryConfirmationStatus.AwaitingTarget);
            string old = Baseline + TimedMarker() + "\n";
            var waiting = tracker.Observe(Account, Target, null, old, true);
            Require(waiting.Status == LegacyEntryConfirmationStatus.AwaitingTarget && waiting.BaselineMarkers == 0);
            Require(tracker.Observe(Account, Target, Target with { SaveId = "other" }, old, true).Status == LegacyEntryConfirmationStatus.AwaitingTarget);
            var selected = Observe(tracker, old);
            Require(selected.Status == LegacyEntryConfirmationStatus.Pending && selected.BaselineMarkers == 1 && selected.NewMarkers == 0);
            Require(!Observe(tracker, old).Confirmed);
            Require(Observe(tracker, old + TimedMarker("2.345") + "\n").Confirmed);
        });
        check("legacy_entry_first_target_read_rebaselines_same_observation_success", () =>
        {
            using var tracker = new LegacyEntryConfirmation(Account, Target, Target with { SaveId = "other" }, Baseline);
            string sameRead = "重新建立公开输出基线\n" + Marker + "\n" + TimedMarker() + "\n";
            var selected = Observe(tracker, sameRead);
            Require(selected.Status == LegacyEntryConfirmationStatus.Pending && selected.BaselineMarkers == 2 && selected.NewMarkers == 0);
            Require(!Observe(tracker, sameRead + "普通进度\n").Confirmed);
            Require(Observe(tracker, sameRead + "普通进度\n" + TimedMarker("3") + "\n").Confirmed);
        });
        check("legacy_entry_waiting_output_is_not_retained_as_continuity_or_success", () =>
        {
            using var tracker = new LegacyEntryConfirmation(Account, Target, null, null);
            Require(tracker.Observe(Account, Target, null, null, true).Status == LegacyEntryConfirmationStatus.AwaitingTarget);
            Require(tracker.Observe(Account, Target, null, "历史内容\n" + TimedMarker() + "\n", true).Status == LegacyEntryConfirmationStatus.AwaitingTarget);
            Require(Observe(tracker, Baseline).Status == LegacyEntryConfirmationStatus.Pending);
            Require(Observe(tracker, Baseline + TimedMarker() + "\n").Confirmed);
        });
        check("legacy_entry_first_target_read_partial_success_remains_historical", () =>
        {
            using var tracker = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(Observe(tracker, Baseline + TimedMarker()).Status == LegacyEntryConfirmationStatus.Pending);
            Require(Observe(tracker, Baseline + TimedMarker() + "\n").Reason == LegacyEntryConfirmationReason.BaselinePartialMarker);
        });
        check("legacy_entry_acquired_selection_changes_invalidate", () =>
        {
            using var tracker = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(Observe(tracker, Baseline).Status == LegacyEntryConfirmationStatus.Pending);
            Require(tracker.Observe(Account, Target, null, Baseline + TimedMarker() + "\n", true).Status == LegacyEntryConfirmationStatus.Invalidated);
            Require(!Observe(tracker, Baseline + TimedMarker() + "\n").Confirmed);
        });
        check("legacy_entry_waiting_context_and_bad_acquisition_output_fail_closed", () =>
        {
            using var accountChanged = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(accountChanged.Observe(Account with { AccountId = "456" }, Target, Target, Baseline, true).Reason == LegacyEntryConfirmationReason.AccountChanged);
            using var targetChanged = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(targetChanged.Observe(Account, Target with { SaveId = "other" }, Target, Baseline, true).Reason == LegacyEntryConfirmationReason.TargetChanged);
            using var rowChanged = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(rowChanged.Observe(Account, Target, Target, Baseline, false).Reason == LegacyEntryConfirmationReason.TargetRowChanged);
            using var unavailable = new LegacyEntryConfirmation(Account, Target, null, Baseline);
            Require(Observe(unavailable, null).Status == LegacyEntryConfirmationStatus.Unknown);
            Require(!Observe(unavailable, Baseline + TimedMarker() + "\n").Confirmed);
        });
        check("legacy_entry_identity_target_selection_and_row_changes_invalidate", () =>
        {
            using var absent = Start();
            Require(absent.Observe(null, Target, Target, Baseline + Marker + "\n", true).Status == LegacyEntryConfirmationStatus.Invalidated);
            using var changedAccount = Start();
            Require(changedAccount.Observe(Account with { AccountId = "456" }, Target, Target, Baseline + Marker + "\n", true).Status == LegacyEntryConfirmationStatus.Invalidated);
            using var changedTarget = Start();
            Require(changedTarget.Observe(Account, Target with { SaveId = "other" }, Target, Baseline + Marker + "\n", true).Status == LegacyEntryConfirmationStatus.Invalidated);
            using var changedSelection = Start();
            Require(changedSelection.Observe(Account, Target, null, Baseline + Marker + "\n", true).Status == LegacyEntryConfirmationStatus.Invalidated);
            using var changedRow = Start();
            Require(changedRow.Observe(Account, Target, Target, Baseline + Marker + "\n", false).Status == LegacyEntryConfirmationStatus.Invalidated);
        });
        check("legacy_entry_disconnect_reconnect_exit_markers_invalidate", () =>
        {
            foreach (string interruption in new[] { "退出", "掉线", "断线", "重连", "连接断开", "重新连接", "未登录", "登录失效", "离线" })
            {
                using var tracker = Start();
                Require(Observe(tracker, Baseline + interruption + "\n" + Marker + "\n").Status == LegacyEntryConfirmationStatus.Invalidated);
            }
        });
        check("legacy_entry_split_disconnect_is_not_lost", () =>
        {
            using var tracker = Start();
            Require(Observe(tracker, Baseline + "断").Status == LegacyEntryConfirmationStatus.Pending);
            Require(Observe(tracker, Baseline + "断线\n" + Marker + "\n").Status == LegacyEntryConfirmationStatus.Invalidated);
        });
        check("legacy_entry_clear_truncate_rewrite_remain_unknown", () =>
        {
            foreach (string changed in new[] { "", "公开", Marker + "\n", "已改写\n" + Marker + "\n" })
            {
                using var tracker = Start();
                Require(Observe(tracker, changed).Status == LegacyEntryConfirmationStatus.Unknown);
                Require(!Observe(tracker, Baseline + Marker + "\n").Confirmed);
            }
        });
        check("legacy_entry_marker_only_history_is_not_assumed_append", () =>
        {
            using var tracker = Start(Marker + "\n");
            var result = Observe(tracker, Marker + "\n" + Marker + "\n");
            Require(result.Status == LegacyEntryConfirmationStatus.Unknown && result.Reason == LegacyEntryConfirmationReason.RepetitiveOutput);
        });
        check("legacy_entry_multiple_fresh_markers_are_ambiguous", () =>
        {
            using var together = Start();
            Require(Observe(together, Baseline + Marker + "\n" + Marker + "\n").Status == LegacyEntryConfirmationStatus.Unknown);
            using var separate = Start();
            Require(Observe(separate, Baseline + Marker + "\n").Confirmed);
            Require(Observe(separate, Baseline + Marker + "\n" + Marker + "\n").Status == LegacyEntryConfirmationStatus.Unknown);
        });
        check("legacy_entry_confirmed_proof_is_revoked_on_context_or_buffer_loss", () =>
        {
            using var row = Start();
            Require(Observe(row, Baseline + Marker + "\n").Confirmed);
            Require(!row.Observe(Account, Target, Target, Baseline + Marker + "\n", false).Confirmed);
            using var buffer = Start();
            Require(Observe(buffer, Baseline + Marker + "\n").Confirmed);
            Require(!Observe(buffer, "").Confirmed);
        });
        check("legacy_entry_missing_oversized_or_invalid_output_is_unknown", () =>
        {
            foreach (string? invalid in new[] { null, new string('x', LegacyEntryConfirmation.MaximumOutputLength + 1), "invalid\0buffer" })
            {
                using var tracker = Start();
                Require(Observe(tracker, invalid).Status == LegacyEntryConfirmationStatus.Unknown);
            }
        });
        check("legacy_entry_snapshot_never_exposes_source_output", () =>
        {
            const string secret = "SYNTHETIC-OUTPUT-MUST-STAY-PRIVATE";
            using var tracker = Start(secret + "\n");
            var result = Observe(tracker, secret + "\n" + Marker + "\n");
            Require(!JsonSerializer.Serialize(result).Contains(secret, StringComparison.Ordinal)
                && !result.ToString().Contains(secret, StringComparison.Ordinal));
        });
        check("legacy_entry_external_invalidation_and_disposal_are_terminal", () =>
        {
            using var tracker = Start();
            tracker.Invalidate();
            Require(Observe(tracker, Baseline + Marker + "\n").Status == LegacyEntryConfirmationStatus.Invalidated);
            using var disposed = Start();
            disposed.Dispose();
            Require(Observe(disposed, Baseline + Marker + "\n").Status == LegacyEntryConfirmationStatus.Invalidated);
        });
    }

    private static LegacyEntryConfirmation Start(string? baseline = Baseline) => new(Account, Target, Target, baseline);
    private static LegacyEntryConfirmationSnapshot Observe(LegacyEntryConfirmation tracker, string? output)
        => tracker.Observe(Account, Target, Target, output, targetRowUnchanged: true);
    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Legacy entry confirmation synthetic check failed.");
    }
}
