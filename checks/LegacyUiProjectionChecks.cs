using DreamAssistant.Core;

public static class LegacyUiProjectionChecks
{
    public static void Run(Catalog catalog, Action<string, Action> check)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(check);

        check("legacy_ui_requires_visible_current_game_uid", () =>
        {
            var result = LegacyUiProjection.Project(Input());
            Require(result.Account == new GameAccountIdentity(LegacyUiProjection.ProviderId, "123456789", "公开昵称"), "public identity was not projected");
            Reject(Input() with { PublicAccountLabel = "账号：旧软件账号\n绑定4399UID：123456789\n到期时间：2099-01-01" });
            Reject(Input() with { PublicAccountLabel = "当前登录4399UID：#49UID" });
            Reject(Input() with { PublicAccountLabel = "当前登录4399UID：0000" });
            Reject(Input() with { PublicAccountLabel = "当前登录4399UID：123\n当前登录4399UID：456" });
            Reject(Input() with { PublicAccountLabel = "当前登录4399UID：123\n到期时间：2099-01-01" });
        });

        check("legacy_ui_only_uid_is_sufficient_and_display_has_safe_fallback", () =>
        {
            var result = LegacyUiProjection.Project(Input() with { PublicAccountLabel = " 当前登录 4399 UID: 123456789 " });
            Require(result.Account.DisplayName == "4399 UID 123456789", "missing nickname became invented identity");
            result = LegacyUiProjection.Project(Input() with { PublicAccountLabel = "49用户名：#用户名\n当前账号：公开账号\n当前登录4399UID：123456789" });
            Require(result.Account.DisplayName == "公开账号", "placeholder nickname was displayed");
        });

        check("legacy_ui_schema_failure_is_not_empty_save_success", () =>
        {
            Reject(Input() with { Headers = ["ID", "其他列表", "最后登陆时间"] });
            Reject(Input() with { Headers = ["ID", "存档标题"] });
            Reject(Input() with { SessionTag = "" });
            Reject(Input() with { SessionTag = "window\0replacement" });
            var result = LegacyUiProjection.Project(Input() with { Rows = [] });
            Require(result.Saves.Count == 0 && result.RowIndices.Count == 0, "readable empty table was not empty");
        });

        check("legacy_ui_filters_empty_slots_and_malformed_rows_without_eight_slot_limit", () =>
        {
            var result = LegacyUiProjection.Project(Input() with
            {
                Rows = [Row(0, "1", "此位置无存档数据"), Row(1, "2", ""), Row(2, "-1", "悟空"),
                    Row(3, "99999999999999", "悟空"), Row(4, "3", "加载中..."), new(5, ["4", "悟空"]),
                    Row(-1, "5", "悟空"), Row(6, "9", "三藏"), Row(7, "42", "悟空 Lv.35")]
            });
            Require(result.Saves.Select(save => save.Slot).SequenceEqual(new[] { 9, 42 }), "invalid rows or fixed slot limit changed projection");
            Require(result.RowIndices[result.Saves[0].Key] == 6 && result.Saves[1].Level == 35, "visible row position or level lost");
        });

        check("legacy_ui_same_names_keep_distinct_slots_and_opaque_keys", () =>
        {
            var input = Input() with { Rows = [Row(0, "1", "悟空"), Row(1, "2", "悟空")] };
            var result = LegacyUiProjection.Project(input);
            Require(result.Saves.Count == 2 && result.Saves[0].Key != result.Saves[1].Key, "same-name saves merged");
            Require(result.Saves.All(save => save.Key.ServerId.StartsWith(LegacyUiProjection.ContextNamespace, StringComparison.Ordinal)
                && save.Key.SaveId.StartsWith(LegacyUiProjection.OpaqueSaveNamespace, StringComparison.Ordinal)), "legacy keys could be mistaken for server identifiers");
            var replaced = LegacyUiProjection.Project(input with { SessionTag = "original-window-lifetime-b" });
            Require(result.Saves[0].Key != replaced.Saves[0].Key, "handle survived replacement window");
            var otherAccount = LegacyUiProjection.Project(input with { PublicAccountLabel = "当前登录4399UID：987654321" });
            Require(result.Saves[0].Key != otherAccount.Saves[0].Key, "handle crossed account boundary");
        });

        check("legacy_ui_preserves_two_character_title_and_unknown_levels", () =>
        {
            const string title = "孙悟空 Lv.35  唐三藏 Lv.42";
            var result = LegacyUiProjection.Project(Input() with { Rows = [Row(0, "0", title), Row(1, "1", "小白龙")] });
            Require(result.Saves[0].CharacterName == title && result.Saves[0].Level is null && result.Saves[0].Slot == 0,
                "dual title was truncated, ambiguous level inferred, or visible zero slot changed");
            Require(result.Saves[1].Level is null, "unknown level was invented");
        });

        check("legacy_ui_ambiguous_duplicate_slots_or_rows_are_not_selectable", () =>
        {
            var result = LegacyUiProjection.Project(Input() with
            {
                Rows = [Row(0, "1", "悟空"), Row(1, "1", "三藏"), Row(2, "2", "白龙"), Row(2, "3", "八戒"), Row(4, "4", "沙僧")]
            });
            Require(result.Saves.Count == 1 && result.Saves[0].Slot == 4, "ambiguous row arbitrarily selected");
        });

        check("legacy_ui_header_mapping_and_output_are_independent_of_mutable_input", () =>
        {
            var cells = new List<string> { "悟空 Lv.35", "2026-10-26 10:00:00", "12" };
            var rows = new List<LegacyUiSaveRow> { new(3, cells) };
            var headers = new List<string> { "存档标题", "最后登录时间", "ID" };
            var result = LegacyUiProjection.Project(Input() with { Headers = headers, Rows = rows });
            cells[0] = "已变更"; rows.Clear(); headers.Clear();
            Require(result.Saves.Single().CharacterName == "悟空 Lv.35" && result.Saves.Single().Slot == 12
                && result.RowIndices[result.Saves.Single().Key] == 3, "projection retained mutable input");
        });
    }

    private static LegacyUiProjectionInput Input() => new("original-window-lifetime-a",
        "49用户名：公开昵称\r\n当前账号：公开账号\r\n当前登录4399UID：123456789",
        ["ID", "存档标题", "最后登陆时间"], [Row(0, "1", "悟空 Lv.35")]);
    private static LegacyUiSaveRow Row(int index, string slot, string title) => new(index, [slot, title, "2026-10-26 10:00:00"]);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject(LegacyUiProjectionInput input)
    {
        try { LegacyUiProjection.Project(input); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid legacy UI evidence was accepted.");
    }
}
