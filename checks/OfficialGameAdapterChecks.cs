using System.Text.Json;
using DreamAssistant.Core;

public static class OfficialGameAdapterChecks
{
    // The process fixture never connects to a network. It tests the application's
    // actual redirected-stdio boundary with a deliberately synthetic peer.
    public static void Run(Catalog catalog, Action<string, Action> check, string pythonExecutable)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (!File.Exists(pythonExecutable)) throw new InvalidOperationException("A Python runtime is required for the offline process checks.");
        void AsyncCheck(string name, Func<Task> action) => check(name, () => action().GetAwaiter().GetResult());

        AsyncCheck("official_adapter_platform_profile_alone_never_starts_game_session", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal", grant: false);
            await Rejected(() => f.Adapter.LoginAsync(CancellationToken.None));
            Require(!f.Adapter.DiagnosticsSnapshot.WorkerRunning && !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "profile-only login became a game session");
        });
        AsyncCheck("official_adapter_leave_and_reenter_preserves_login",async () =>
        {
            using var f=new Fixture(pythonExecutable,"normal");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);
            var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None)).Single();
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            await f.Adapter.LeaveSaveAsync(account,save.Key,CancellationToken.None);
            Require(f.Adapter.DiagnosticsSnapshot.WorkerRunning && !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed,"leave must preserve login only");
            Require((await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None)).Key==save.Key,"reentry");
        });
        AsyncCheck("slot_changes_bound_to_displayed_account_and_reloaded_after_confirmation",async () =>
        {
            using var f=new Fixture(pythonExecutable,"slot-edit");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);
            string create=f.Adapter.SlotTicket(account,2,true)!;
            Require(create!=null && f.Adapter.SlotTicket(account,2,false)==null &&
                f.Adapter.SlotTicket(account,1,false)==null,"wrong slot state");
            var made=await f.Adapter.ChangeSlotAsync(account,2,create!,[20001,20002],"确认创建",CancellationToken.None);
            Require(made=="completed" && f.Adapter.SlotTicket(account,2,true)==null,"creation readback");
            var key=f.Adapter.SlotTicket(account,2,false)!;
            var removed=await f.Adapter.ChangeSlotAsync(account,2,key,[],"确认删除",CancellationToken.None);
            Require(removed=="completed" && f.Adapter.SlotTicket(account,2,false)==null,"deletion readback");
            Require(await f.Adapter.ChangeSlotAsync(account,2,key,[],"确认删除",CancellationToken.None)=="stale","no replay");
        });
        AsyncCheck("official_adapter_normal_offline_pipeline_preserves_real_rid_and_clears_refresh_selection", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var saves = await f.Adapter.GetSavesAsync(account, CancellationToken.None);
            Require(saves.Single().LastLogout?.ToUnixTimeMilliseconds()==1700000000000,"record logout time");
            Require(f.Adapter.UnavailableSlots(account).SequenceEqual([new UnavailableSaveSlot(1,false),new UnavailableSaveSlot(2,true)]) &&
                f.Adapter.UnavailableSlots(account with {AccountId="different"}).Count==0,"slot type, identity or inferred gap");
            Require(saves[0].LastLogout?.ToUnixTimeMilliseconds()==1700000000000,"per record logout");
            Require(account.AccountId == "123" && saves.Count == 1 && saves[0].Slot == 4 && saves[0].Key.SaveId == "3", "filtering renumbered rid or admitted blocked slot");
            var selected = await f.Adapter.SelectSaveAsync(account, saves[0].Key, CancellationToken.None);
            Require(selected.Key == saves[0].Key && f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "confirmed scene was not selected");
            var refreshed = await f.Adapter.RefreshAsync(account, CancellationToken.None);
            Require(refreshed?.Account == account && refreshed.SelectedSave is null && !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "refresh carried scene across connections");
            var diagnostic = JsonSerializer.Serialize(f.Adapter.DiagnosticsSnapshot);
            Require(!diagnostic.Contains(Fixture.FakeToken, StringComparison.Ordinal) && !diagnostic.Contains("synthetic-player", StringComparison.Ordinal) && !diagnostic.Contains("\"AccountId\"", StringComparison.Ordinal), "diagnostic retained identity or grant");
            await f.Adapter.LogoutAsync(CancellationToken.None);
            Require(!f.Adapter.DiagnosticsSnapshot.WorkerRunning && !f.Session.Snapshot.PlatformLoggedIn, "logout retained worker or browser grant");
        });
        foreach (var mode in new[] { "wrong-uid", "duplicate-rid", "wrong-slot", "wrong-reply-id", "empty-conflict", "empty-repeat", "empty-zero" })
        {
            var captured = mode;
            AsyncCheck("official_adapter_rejects_" + mode.Replace('-', '_'), async () =>
            {
                using var f = new Fixture(pythonExecutable, captured);
                await Rejected(() => f.Adapter.LoginAsync(CancellationToken.None));
                Require(!f.Adapter.DiagnosticsSnapshot.WorkerRunning && !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "invalid response retained usable worker");
            });
        }
        AsyncCheck("official_adapter_sent_entry_without_scene_confirmation_is_rejected", async () =>
        {
            using var f = new Fixture(pythonExecutable, "unconfirmed");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await Rejected(() => f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None));
            Require(!f.Adapter.DiagnosticsSnapshot.SelectedConfirmed && !f.Adapter.DiagnosticsSnapshot.WorkerRunning, "sent entry became confirmation");
        });
        AsyncCheck("official_adapter_reports_save_entry_version_rejection", async () =>
        {
            using var f = new Fixture(pythonExecutable, "entry-version-rejected");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None)).Single();
            await Rejected(() => f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None));
            Require(f.Adapter.BackendErrorCode == "EntryClientVersionRejected" &&
                f.Adapter.DiagnosticCode == "EntryClientVersionRejected" &&
                f.Adapter.Hint.Contains("游戏版本验证失败", StringComparison.Ordinal) &&
                !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "entry version rejection was reported as generic or successful");
        });
        AsyncCheck("official_adapter_keeps_worker_when_public_version_is_unavailable", async () =>
        {
            using var f = new Fixture(pythonExecutable, "entry-version-unavailable");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None)).Single();
            await Rejected(() => f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None));
            Require(f.Adapter.BackendErrorCode == "EntryVersionUnavailable" &&
                f.Adapter.DiagnosticCode == "EntryVersionUnavailable" &&
                f.Adapter.Hint.Contains("无法读取官方客户端版本", StringComparison.Ordinal) &&
                f.Adapter.DiagnosticsSnapshot.WorkerRunning &&
                !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "version lookup failure lost the authenticated worker");
            Require((await f.Adapter.GetSavesAsync(account, CancellationToken.None)).Single().Key == save.Key,
                "verified save list was lost after version lookup failure");
        });
        AsyncCheck("official_adapter_cancellation_closes_worker_and_disallows_late_selection", async () =>
        {
            using var f = new Fixture(pythonExecutable, "slow-select");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            try { await f.Adapter.SelectSaveAsync(account, save.Key, cancel.Token); throw new InvalidOperationException("Cancellation was ignored."); }
            catch (OperationCanceledException) { }
            Require(!f.Adapter.DiagnosticsSnapshot.WorkerRunning && !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "cancelled process can complete later");
            await Rejected(() => f.Adapter.GetSavesAsync(account, CancellationToken.None));
        });
        AsyncCheck("official_adapter_certificate_error_has_fixed_safe_diagnostic", async () =>
        {
            using var f = new Fixture(pythonExecutable, "pin-rejected");
            await Rejected(() => f.Adapter.LoginAsync(CancellationToken.None));
            Require(f.Adapter.DiagnosticCode == "CertificateRejected" && !f.Adapter.DiagnosticsSnapshot.WorkerRunning, "pin failure was not surfaced safely");
        });
        AsyncCheck("official_resources_are_bound_to_selected_save_and_preserve_large_and_zero_balances", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await Rejected(() => f.Adapter.ReadResourcesAsync(account,save.Key,false,CancellationToken.None));
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            var data = await f.Adapter.ReadResourcesAsync(account,save.Key,false,CancellationToken.None);
            Require(data.Save == save.Key && data.Values["souls"].Available == 3200000000L && data.Values["points"].Available == 0, "resource truncation or lost zero");
            Require(!data.Values.ContainsKey("stamina"), "missing resource fabricated as zero");
        });
        AsyncCheck("official_resources_reject_other_role_and_do_not_renew_old_observation", async () =>
        {
            foreach (var mode in new[] { "wrong-resource-rid", "stale-resources" })
            {
                using var f = new Fixture(pythonExecutable, mode);
                var account = await f.Adapter.LoginAsync(CancellationToken.None);
                var save = (await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
                await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
                if (mode == "wrong-resource-rid") await Rejected(() => f.Adapter.ReadResourcesAsync(account,save.Key,false,CancellationToken.None));
                else
                {
                    var result = await f.Adapter.ReadResourcesAsync(account,save.Key,false,CancellationToken.None);
                    Require(DateTimeOffset.UtcNow-result.ObservedAt > TimeSpan.FromMinutes(2), "stale observation was renewed by read");
                }
            }
        });
        AsyncCheck("official_adapter_passive_connection_check_preserves_confirmed_scene_without_reauth", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None);
            Require(await f.Adapter.CheckConnectionAsync(account, CancellationToken.None), "existing live connection was rejected");
            Require(f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "passive check cleared scene confirmation");
        });
        AsyncCheck("official_resource_sync_preserves_selection_and_separates_config_references", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None);
            var data = await f.Adapter.ReadResourcesAsync(account, save.Key, true, CancellationToken.None);
            Require(data.Save == save.Key && f.Adapter.DiagnosticsSnapshot.SelectedConfirmed, "sync lost selection");
            Require(data.Quotas.Count == 2 && data.Quotas[0].UsageRecorded && !data.Quotas[1].UsageRecorded, "recorded/reference distinction lost or 999 admitted");
        });
        foreach(var mode in new[]{"item-dual","item-duplicate-key","item-missing-role"})
        {
            AsyncCheck("inventory_roles_"+mode,async()=>
            {
                using var f=new Fixture(pythonExecutable,mode);
                var account=await f.Adapter.LoginAsync(CancellationToken.None);
                var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
                await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
                if(mode!="item-dual")
                {
                    await Rejected(()=>f.Adapter.ReadInventoryAsync(account,save.Key,CancellationToken.None));
                    return;
                }
                var view=await f.Adapter.ReadInventoryAsync(account,save.Key,CancellationToken.None);
                var row=view.Items!.Rows.Single();
                Require(row.SecondRole=="B Lv.42" && row.SecondActionKey!=null,"role missing");
                var result=await f.Adapter.ApplyInventoryActionAsync(account,save.Key,row.SecondActionKey!,CancellationToken.None);
                Require(result.Status=="completed","second role failed");
            });
        }
        AsyncCheck("alchemy_stdio_resume_missing_score_and_verify_reward_after_finish", async () =>
        {
            using var f=new Fixture(pythonExecutable,"alchemy-session");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);
            var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            var previous=await f.Adapter.ReadInventoryAsync(account,save.Key,CancellationToken.None);
            Require(previous.AlchemyEntry=="resume","active game was not detected");
            var round=await f.Adapter.PlayAlchemyAsync(account,save.Key,"resume",-1,CancellationToken.None);
            Require(round.RewardBefore==4 && !round.ScoreKnown && !round.ShouldFinish(3500,5000),"unverified resume");
            var end=await f.Adapter.PlayAlchemyAsync(account,save.Key,"finish",-1,CancellationToken.None);
            var fresh=await f.Adapter.ReadInventoryAsync(account,save.Key,CancellationToken.None);
            Require(end.ScoreKnown && end.Score==5100 && end.Reward==28 && end.Status=="ended" &&
                fresh.AlchemyEntry=="used" && AlchemyTurn.RewardCheck(round.RewardBefore,fresh.Items,end.Reward).Contains("与回执相符"),"reward check");
        });
        AsyncCheck("inventory_stdio_binds_selected_save_and_preserves_unknown_bag", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await Rejected(() => f.Adapter.ReadInventoryAsync(account, save.Key, CancellationToken.None));
            await f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None);
            var inventory = await f.Adapter.ReadInventoryAsync(account, save.Key, CancellationToken.None);
            Require(inventory.Save == save.Key && inventory.Items is { Used: 1, Remaining: 3 }
                && inventory.Items.Rows[0].Quantity == 150 && inventory.Equipment is null && inventory.Souls == 0 &&
                inventory.Pets is null && inventory.Mounts is null,
                "inventory response lost save, stack quantity, slots, souls, or unknown state");
            var action = await f.Adapter.ApplyInventoryActionAsync(account, save.Key,
                inventory.Items!.Rows[0].ActionKey!, CancellationToken.None);
            Require(action is { Status: "completed", Inventory.Items.Used: 1 }
                && action.Inventory.Items.Rows[0].Quantity == 149 && action.Inventory.Souls == 3200000000,
                "inventory action lost confirmation or refreshed count");
        });
        AsyncCheck("companion_inventory_stdio_keeps_bags_separate_and_bound_to_the_current_save", async () =>
        {
            using var f = new Fixture(pythonExecutable, "companion-inventory");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var saves = await f.Adapter.GetSavesAsync(account, CancellationToken.None);
            var first = saves.Single(save => save.Slot == 4);
            var second = saves.Single(save => save.Slot == 5);
            await f.Adapter.SelectSaveAsync(account, first.Key, CancellationToken.None);
            var inventory = await f.Adapter.ReadInventoryAsync(account, first.Key, CancellationToken.None);
            Require(inventory.Save == first.Key && inventory.Pets is { Used: 1, Remaining: 11 } &&
                inventory.Pets.Rows[0] is { Level: 17, HealthAptitude: 204, AttackAptitude: 0, DefenseAptitude: null } &&
                inventory.Mounts is { Used: 0, Remaining: 5 }, "pet attributes, mount emptiness or capacity lost");

            await f.Adapter.SelectSaveAsync(account, second.Key, CancellationToken.None);
            await Rejected(() => f.Adapter.ReadInventoryAsync(account, first.Key, CancellationToken.None));
            inventory = await f.Adapter.ReadInventoryAsync(account, second.Key, CancellationToken.None);
            Require(inventory.Save == second.Key && inventory.Pets is null && inventory.Mounts is { Used: 1, Capacity: null } &&
                inventory.Mounts.Rows[0] is { Name: "样例坐骑", Level: null }, "companion rows leaked between saves or reused unknown capacity");
        });
        AsyncCheck("inventory_stdio_decodes_feathers_and_weekly_purchases_without_leaking_between_saves", async () =>
        {
            using var f = new Fixture(pythonExecutable, "weekly-shop-and-feathers");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var saves = await f.Adapter.GetSavesAsync(account, CancellationToken.None);
            var first = saves.Single(save => save.Slot == 4);
            var second = saves.Single(save => save.Slot == 5);
            await f.Adapter.SelectSaveAsync(account, first.Key, CancellationToken.None);
            var before = await f.Adapter.ReadInventoryAsync(account, first.Key, CancellationToken.None);
            Require(before.Feathers is { Used: 1, Remaining: 59 } &&
                before.Feathers.Rows[0] is { ItemId: 691000001, Quantity: 2, QualityCode: 1 } &&
                before.WeeklyShopPurchases?.GetValueOrDefault(120320007u) == 1, "nonempty scene data did not survive the worker");
            await f.Adapter.SelectSaveAsync(account, second.Key, CancellationToken.None);
            var after = await f.Adapter.ReadInventoryAsync(account, second.Key, CancellationToken.None);
            Require(after.Feathers is { Used: 0, Remaining: 60 } && after.WeeklyShopPurchases is null,
                "an unknown quota or empty bag reused values from the previous save");
        });
        AsyncCheck("inventory_stdio_keeps_other_save_balance_unknown", async () =>
        {
            using var f = new Fixture(pythonExecutable, "wrong-inventory-balance");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None);
            var inventory = await f.Adapter.ReadInventoryAsync(account, save.Key, CancellationToken.None);
            Require(inventory.Items is { Used: 1 } && inventory.Souls is null,
                "balance from another save became part of the inventory");
        });
        AsyncCheck("inventory_stdio_preserves_equipment_quality_part_and_lock", async () =>
        {
            using var f = new Fixture(pythonExecutable, "equipment-preview");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None);
            var inventory = await f.Adapter.ReadInventoryAsync(account, save.Key, CancellationToken.None);
            var rows = inventory.Equipment?.Rows ?? throw new InvalidOperationException("No equipment bag");
            Require(rows[0] is { QualityCode: 31, EquipmentPart: "ornament", Locked: true } &&
                rows[1] is { QualityCode: 1101, EquipmentPart: "armor", Locked: false } &&
                rows[2] is { QualityCode: null, EquipmentPart: null, Locked: null }, "Equipment metadata changed over stdio");
            Require(EquipmentOrganization.QualityName(rows[0].QualityCode) == "史诗（紫）" &&
                EquipmentOrganization.QualityName(10) == "深渊" && EquipmentOrganization.QualityName(rows[1].QualityCode) == "冥夜" &&
                EquipmentOrganization.QualityName(1302) == "妄魇" && EquipmentOrganization.PartName("weaponTwoMo") == "第二心法武器",
                "Extended quality and part grouping changed");
        });
        AsyncCheck("inventory_stdio_rejects_a_reply_with_no_confirmed_save", async () =>
        {
            using var f = new Fixture(pythonExecutable, "wrong-inventory-save");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account, CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account, save.Key, CancellationToken.None);
            await Rejected(() => f.Adapter.ReadInventoryAsync(account, save.Key, CancellationToken.None));
        });
        AsyncCheck("material_trial_stdio_binds_confirmed_save_and_requires_matching_run", async () =>
        {
            using var f = new Fixture(pythonExecutable, "normal");
            var account = await f.Adapter.LoginAsync(CancellationToken.None);
            var save = (await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            var id = Guid.NewGuid();
            await Rejected(() => f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None));
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            var entered = await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None);
            Require(entered.RunId == id && entered.Status == "entered","entry became completion or lost run identity");
            var settled = await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None);
            Require(settled.RunId == id && settled.Status == "confirmed" && settled.RewardRows is null,"settlement or missing reward interpretation incorrect");
        });
        AsyncCheck("material_adapter_preserves_each_map_identity_over_process_boundary", async () =>
        {
            using var f = new Fixture(pythonExecutable,"normal");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);
            var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            foreach (int map in new[]{59,60,61,62,513,460,461,515,516,10260,10300,10350,10360,10390,10400,2068,6021,6002,6213,2007,9001,9002,9003,9004,9005,9006,9007,9008,9009,9011,9012,9013,9014,9015,9016,9017,9018,90001,90008,90012})
            {
                var id=Guid.NewGuid();
                var entered=await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None,map,false,60);
                var settled=await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None,map,false,60);
                Require(entered.Status=="entered" && settled.Status=="confirmed","map-specific process round failed");
            }
        });
        AsyncCheck("special_entrance_binding_survives_stdio_and_rejects_wrong_pair",async()=>
        {
            using var f=new Fixture(pythonExecutable,"special-entrance");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            await Rejected(()=>f.Adapter.MaterialTrialAsync(account,save.Key,Guid.NewGuid(),true,CancellationToken.None,1049,true,60,372446804));
            foreach(var mid in new[]{60,1045})
            {
                var id=Guid.NewGuid();var entered=await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None,mid,true,60,372446803);
                var settled=await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None,mid,true,60,372446803);
                Require(entered.Status=="entered" && settled.Status=="confirmed","special context lost");
            }
        });
        AsyncCheck("companion_all_31_bindings_survive_private_stdio",async()=>
        {
            using var f=new Fixture(pythonExecutable,"companion-entrance");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            foreach(var map in DungeonExecutionCatalog.Maps.Where(m=>m.ExecutionCategory is "mount" or "pet" or "pet-training"))
            foreach(var mid in new[]{map.MapId}.Concat(map.ContinuationMaps??[]))
            {
                var id=Guid.NewGuid();var entered=await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None,mid,false,60,map.SpecialEntranceId);
                var settled=await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None,mid,false,60,map.SpecialEntranceId);
                Require(entered.Status=="entered" && settled.Status=="confirmed","companion identity lost over stdio");
            }
        });
        AsyncCheck("guardian_ancient_forest_twenty_bindings_survive_private_stdio",async()=>
        {
            using var f=new Fixture(pythonExecutable,"guardian-ancient-forest");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            foreach(var map in DungeonExecutionCatalog.Maps.Where(m=>m.ExecutionCategory is "guardian" or "ancient" or "forest"))
            foreach(var mid in new[]{map.MapId}.Concat(map.ContinuationMaps??[]))
            {
                var id=Guid.NewGuid();var entered=await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None,mid,true,60,map.SpecialEntranceId);
                var settled=await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None,mid,true,60,map.SpecialEntranceId);
                Require(entered.Status=="entered" && settled.Status=="confirmed","fixed entry binding lost over stdio");
            }
            await Rejected(()=>f.Adapter.MaterialTrialAsync(account,save.Key,Guid.NewGuid(),true,CancellationToken.None,2127,true,60,369413931));
        });
        AsyncCheck("activity_choices_dynamic_resolution_and_basket_survive_stdio",async()=>
        {
            using var f=new Fixture(pythonExecutable,"activity");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            var resources=await f.Adapter.ReadResourcesAsync(account,save.Key,false,CancellationToken.None);
            Require(resources.Values["zhu-xie-current"].Available==3,"challenge progress lost");
            foreach(var choice in ActivityExecutionCatalog.Variants)
            {
                var map=choice.Map with { ReserveStamina=60,DoNotClear=choice.ControlId!=372070188 };
                if(map.MapId<0) map=await f.Adapter.ResolveActivityAsync(account,save.Key,map,CancellationToken.None);
                var id=Guid.NewGuid();
                var entered=await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None,map.MapId,map.DoNotClear,60,map.SpecialEntranceId,map.MapId==2139);
                var result=await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None,map.MapId,map.DoNotClear,60,map.SpecialEntranceId);
                Require(entered.Status=="entered" && result.Status=="confirmed","activity binding lost");
            }
            await Rejected(()=>f.Adapter.MaterialTrialAsync(account,save.Key,Guid.NewGuid(),true,CancellationToken.None,-1,true,60,371149055));
            await Rejected(()=>f.Adapter.MaterialTrialAsync(account,save.Key,Guid.NewGuid(),true,CancellationToken.None,2139,true,60,369433508));
        });
        foreach(var mode in new[]{"daily-normal","daily-rejected","daily-unknown","daily-wrong-step","daily-wrong-save","daily-missing"})
        {
            var captured=mode;
            AsyncCheck("daily_claim_stdio_"+mode.Replace('-','_'),async()=>
            {
                using var f=new Fixture(pythonExecutable,captured);
                var account=await f.Adapter.LoginAsync(CancellationToken.None);
                var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None)).Single();
                await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
                foreach(var flow in DailyExecutionCatalog.Workflows)
                {
                    var id=Guid.NewGuid();
                    if(captured is "daily-wrong-step" or "daily-wrong-save" or "daily-missing")
                    {await Rejected(()=>f.Adapter.DailyStepAsync(account,save.Key,flow,0,Guid.NewGuid(),id,CancellationToken.None));break;}
                    var reply=await f.Adapter.DailyStepAsync(account,save.Key,flow,0,Guid.NewGuid(),id,CancellationToken.None);
                    Require(reply.RunId==id && reply.Status==(captured=="daily-normal"?"confirmed":captured=="daily-rejected"?"rejected":"uncertain"),"daily confirmation lost");
                }
            });
        }
        foreach(var mode in new[]{"points-normal","points-zero","points-unknown","points-mismatch","points-rejected","points-missing","points-negative","points-false-free"})
        {
            var captured=mode;
            AsyncCheck("point_accounting_stdio_"+captured.Replace('-', '_'),async()=>
            {
                using var f=new Fixture(pythonExecutable,captured);
                var account=await f.Adapter.LoginAsync(CancellationToken.None);var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
                await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
                var id=Guid.NewGuid();
                Task<MaterialTrialReply> Begin()=>f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None,2084,true,60,369540338,false,true,500,100);
                if(captured is "points-missing" or "points-negative" or "points-false-free") { await Rejected(Begin);return; }
                var result=await Begin();
                Require(result.PointsSpent==(captured=="points-unknown"?null:captured=="points-zero" || captured=="points-rejected"?0:captured=="points-mismatch"?150:100),"actual point amount lost or inferred");
                if(captured=="points-rejected") { Require(result.Status=="rejected" && result.Error=="PointBudgetExceeded","point rejection lost");return; }
                var settled=await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None,2084,true,60,369540338,false,true,500,100);
                Require(settled.PointsSpent==result.PointsSpent && settled.PointStatus==result.PointStatus,"point accounting changed at settlement");
            });
        }
        foreach (var mode in new[] { "drop-details", "partial-drops", "partial-without-drops", "bad-drop-count", "duplicate-drops", "premature-drops" })
        {
            var captured = mode;
            AsyncCheck("material_trial_validates_" + mode.Replace('-', '_'), async () =>
            {
                using var f = new Fixture(pythonExecutable, captured);
                var account = await f.Adapter.LoginAsync(CancellationToken.None);
                var save = (await f.Adapter.GetSavesAsync(account,CancellationToken.None))[0];
                await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
                var id = Guid.NewGuid();
                if (captured == "premature-drops")
                    await Rejected(() => f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None));
                else
                {
                    await f.Adapter.MaterialTrialAsync(account,save.Key,id,true,CancellationToken.None);
                    if (captured is "drop-details" or "partial-drops")
                    {
                        var result = await f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None);
                        Require(result.Drops is { Count: 1 } && result.Drops[0] == new MaterialDrop(102000015,"桃木枝",3),"drop projection lost over stdio");
                        Require(result.PartialDropDetails == (captured == "partial-drops"),"drop completeness lost over stdio");
                    }
                    else await Rejected(() => f.Adapter.MaterialTrialAsync(account,save.Key,id,false,CancellationToken.None));
                }
            });
        }
        foreach(var mode in new[]{"prepared-normal","prepared-wrong-key","prepared-wrong-name","prepared-wrong-save","prepared-route","prepared-null-steps","prepared-overview","prepared-bad-overview","prepared-overview-invalid-quota","prepared-overview-invalid-progress","prepared-wanted","prepared-wanted-invalid","prepared-wanted-missing"})
        {
            string captured=mode;
            AsyncCheck("daily_prepared_stdio_"+mode.Replace('-','_'),async()=>
            {
                using var f=new Fixture(pythonExecutable,captured);var account=await f.Adapter.LoginAsync(CancellationToken.None);
                var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None)).Single();await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
                if(captured.Contains("wanted"))
                {
                    if(captured!="prepared-wanted") await Rejected(()=>f.Adapter.ReadWantedAsync(account,save.Key,CancellationToken.None));
                    else Require((await f.Adapter.ReadWantedAsync(account,save.Key,CancellationToken.None)).Single().Remaining==3,"wanted counter lost");
                    return;
                }
                if(captured.Contains("overview"))
                {
                    if(captured!="prepared-overview")await Rejected(()=>f.Adapter.ReadDailyOverviewAsync(account,save.Key,CancellationToken.None));
                    else
                    {
                        var view=await f.Adapter.ReadQuestOverviewAsync(account,save.Key,CancellationToken.None);
                        Require(view.Rows.Single() is {Completed:true,RewardId:70001,Required:2,Progress:2} && view.Quota?.Remaining==3,"quest state lost");
                    }
                    return;
                }
                var task=FeatureOrganization.CreateAction(catalog.Button("BTN-370062325"));task.Daily.Count=3;task.Daily.AllowItems=true;task.Daily.ItemLimit=3;var invocation=Guid.NewGuid();
                if(captured!="prepared-normal"){await Rejected(()=>f.Adapter.PrepareDailyAsync(account,save.Key,task,invocation,CancellationToken.None));return;}
                var flow=await f.Adapter.PrepareDailyAsync(account,save.Key,task,invocation,CancellationToken.None);Require(flow.Steps.Count==2,"preparation did not expand");
                await Rejected(()=>f.Adapter.DailyStepAsync(account,save.Key,flow with { Name=flow.Name },0,invocation,Guid.NewGuid(),CancellationToken.None));
                var reply=await f.Adapter.DailyStepAsync(account,save.Key,flow,0,invocation,Guid.NewGuid(),CancellationToken.None);Require(reply.Status=="confirmed","prepared reply lost");
                await f.Adapter.LogoutAsync(CancellationToken.None);await Rejected(()=>f.Adapter.DailyStepAsync(account,save.Key,flow,1,invocation,Guid.NewGuid(),CancellationToken.None));
            });
        }
        AsyncCheck("official_adapter_scene_rejection_preserves_authenticated_worker",async()=>
        {
            using var f=new Fixture(pythonExecutable,"scene-lost-state");
            var account=await f.Adapter.LoginAsync(CancellationToken.None);
            var save=(await f.Adapter.GetSavesAsync(account,CancellationToken.None)).Single();
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            Require(await f.Adapter.CheckConnectionAsync(account,CancellationToken.None),"scene loss was treated as logout");
            Require(f.Adapter.DiagnosticsSnapshot.WorkerRunning && !f.Adapter.DiagnosticsSnapshot.SelectedConfirmed,"scene loss retained stale role or killed login");
            await f.Adapter.SelectSaveAsync(account,save.Key,CancellationToken.None);
            Require(f.Adapter.DiagnosticsSnapshot.SelectedConfirmed,"could not reselect on existing worker");
        });
        foreach (var mode in new[] { "closed-state", "wrong-state-uid" })
        {
            var captured = mode;
            AsyncCheck("official_adapter_passive_check_clears_" + mode.Replace('-', '_'), async () =>
            {
                using var f = new Fixture(pythonExecutable, captured);
                var account = await f.Adapter.LoginAsync(CancellationToken.None);
                Require(!await f.Adapter.CheckConnectionAsync(account, CancellationToken.None), "closed or mismatched state was accepted");
                Require(!f.Adapter.DiagnosticsSnapshot.WorkerRunning && f.Adapter.DiagnosticCode == "SessionEnded", "lost connection retained worker or misleading status");
                Require(!await f.Adapter.CheckConnectionAsync(account, CancellationToken.None), "passive check restarted a worker");
            });
        }
    }

    private static async Task Rejected(Func<Task> action)
    {
        try { await action(); }
        catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or GameAccountSessionExpiredException) { return; }
        throw new InvalidOperationException("Expected rejection was not raised.");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private sealed class Fixture : IDisposable
    {
        public const string FakeToken = "synthetic-only-grant-never-a-real-secret";
        private readonly string directory = Path.Combine(Path.GetTempPath(), "dream-offline-worker-" + Guid.NewGuid().ToString("N"));
        public OfficialWebLoginSession Session { get; } = new();
        public OfficialGameAccountAdapter Adapter { get; }
        private readonly string nonce = OfficialWebLoginSession.CreateNonce();
        private readonly long generation;
        public Fixture(string python, string mode, bool grant = true)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "official_game_backend.py"), Peer.Replace("__MODE__", mode, StringComparison.Ordinal));
            generation = Session.BeginNavigation(nonce);
            Send("bridge-ready", new { contractVersion = 1 });
            Send("platform-profile", new { loggedIn = true, profile = new { uid = "123", userName = "synthetic-user", displayName = "synthetic-player" } });
            Adapter = new(Session, _ =>
            {
                if (grant)
                {
                    Require(Session.BeginAuthorization("synthetic-request"), "fixture authorization request rejected");
                    Send("game-auth-response", new
                    {
                        gameId = "100036512", token = FakeToken, userAgent = "Synthetic offline check",
                        profile = new { uid = "123", userName = "synthetic-user", displayName = "synthetic-player" }
                    }, "synthetic-request");
                }
                return Task.CompletedTask;
            }, directory, python);
        }
        private void Send(string type, object payload, string? requestId = null)
            => Require(Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage,
                JsonSerializer.Serialize(new { channel = OfficialWebLoginSession.MessageChannel, nonce, type, requestId, payload }), generation), "fixture message rejected");
        public void Dispose()
        {
            Adapter.Dispose(); Session.Dispose();
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
        private const string Peer = """
import json, sys, time
MODE = '__MODE__'
selected = None
connect_count = 0
map_id = 60
for line in sys.stdin:
    request = json.loads(line)
    command = request['command']
    rid = request['id']
    if MODE == 'pin-rejected':
        print(json.dumps({'id': rid, 'ok': False, 'error': 'certificate-pin-mismatch'}), flush=True)
        continue
    if command == 'connect':
        connect_count += 1
        assert connect_count == 1
        assert request['token'] == 'synthetic-only-grant-never-a-real-secret'
        assert not any(request['token'] in arg for arg in sys.argv)
        assert sys.flags.ignore_environment and sys.flags.no_user_site and sys.flags.dont_write_bytecode
        selected = None
    if command == 'select':
        if MODE == 'entry-version-rejected':
            print(json.dumps({'id': rid, 'ok': False, 'error': 'EntryClientVersionRejected'}), flush=True)
            continue
        if MODE == 'entry-version-unavailable':
            print(json.dumps({'id': rid, 'ok': False, 'error': 'EntryVersionUnavailable'}), flush=True)
            continue
        if MODE == 'slow-select': time.sleep(5)
        selected = None if MODE == 'unconfirmed' else request['rid']
    if command == 'leave-save':
        assert request['rid']==selected
        selected=None
    if command == 'refresh': selected = None
    if command == 'state' and MODE == 'scene-lost-state': selected = None
    saves = [
        {'rid': 0, 'slot': 1, 'characterName': 'blocked', 'level': None, 'canEnter': False, 'status': 'blocked'},
        {'rid': 3, 'slot': 4, 'characterName': 'Synthetic role', 'level': 42, 'lastLogoutMs': 1700000000000, 'canEnter': True, 'status': 'ready'}]
    if MODE == 'duplicate-rid': saves.append(dict(saves[1]))
    if MODE in ('companion-inventory','weekly-shop-and-feathers'):
        saves.append({'rid': 4, 'slot': 5, 'characterName': 'Synthetic role 2', 'level': 20, 'canEnter': True, 'status': 'ready'})
    if MODE == 'wrong-slot': saves[1]['slot'] = 1
    result = {'connected': not (MODE == 'closed-state' and command == 'state'), 'account': {'uid': '456' if MODE == 'wrong-uid' or (MODE == 'wrong-state-uid' and command == 'state') else '123', 'displayName': 'synthetic-player'},
              'saves': saves, 'selectedRid': selected, 'protocolVersion': 587,
              'emptySlots':{'empty-conflict':[4],'empty-repeat':[2,2],'empty-zero':[0]}.get(MODE,[2])}
    if MODE=='slot-edit':
        result['slotActions']={'2':'a'*32}
        if command=='change-slot':
            assert request['slot']==2
            if request['roles']:
                assert request['roles']==[20001,20002] and request['confirmation']=='确认创建' and request['key']=='a'*32
                saves.append({'rid':1,'slot':2,'characterName':'模拟角色','level':1,'canEnter':True})
                result['emptySlots']=[]
                result['slotActions']={'2':'b'*32}
            else:
                assert request['confirmation']=='确认删除' and request['key']=='b'*32
            result={'status':'completed','session':result}
    if command == 'resources':
        result['resources']={'rid':1 if MODE == 'wrong-resource-rid' else selected,
            'observedAt':int(time.time()*1000)-(300000 if MODE == 'stale-resources' else 0),
            'values':{'souls':3200000000,'points':0},'quotas':[
                {'id':10,'name':'Synthetic A','family':'dungeon','remaining':2,'used':1,'limit':3,'period':'daily','poolId':'quota:10','usageRecorded':True},
                {'id':11,'name':'Synthetic B','family':'dungeon','remaining':3,'used':0,'limit':3,'period':'daily','poolId':'quota:11','usageRecorded':False},
                {'id':12,'name':'Synthetic internal','family':'dungeon','remaining':999,'used':0,'limit':999,'period':'daily','poolId':'quota:12','usageRecorded':True}]}
    if command=='resources' and MODE=='activity': result['resources']['values']['zhu-xie-current']=3
    if command in ('inventory', 'inventory-action'):
        quantity = 150
        if command == 'inventory-action':
            assert request.pop('actionKey') == ('b'*32 if MODE=='item-dual' else 'a1b2c3d4e5f678901234567890123456')
            quantity = 149
        assert selected is not None and set(request) == {'id','command'}
        if MODE == 'wrong-inventory-save':
            result['selectedRid'] = None
        result['resources'] = {'rid': selected + (1 if MODE == 'wrong-inventory-balance' else 0),
            'values': {'souls': 3200000000 if command == 'inventory-action' else 0}}
        result = {'session': result, 'inventory': {'equipment': None,
            'items': {'capacity': 4, 'used': 1, 'rows': [
                {'itemId': 110000003, 'name': '蜈蚣皮', 'category': '材料',
                 'quantity': quantity, 'description': '', 'level': None, 'attributes': {},
                 'actionKey': 'a1b2c3d4e5f678901234567890123456'}
            ]}}}
        if MODE in ('item-dual','item-duplicate-key','item-missing-role'):
            row=result['inventory']['items']['rows'][0]
            row.update(primaryRole='A Lv.36',secondActionKey=row['actionKey'] if MODE=='item-duplicate-key' else 'b'*32)
            if MODE!='item-missing-role':row['secondRole']='B Lv.42'
        if MODE=='alchemy-session':
            done=globals().get('alchemy_done',False)
            result['inventory']['alchemyEntry']='used' if done else 'resume'
            result['inventory']['items']['rows'][0].update(itemId=105200006,quantity=32 if done else 4)
        if MODE == 'equipment-preview':
            result['inventory']['equipment'] = {'capacity': 10, 'used': 3, 'rows': [
                {'itemId': 235000007, 'name': '样例饰品', 'category': '饰品', 'quantity': 1,
                 'description': '', 'attributes': {}, 'qualityCode': 31, 'equipmentPart': 'ornament', 'locked': True},
                {'itemId': 211011001, 'name': '样例防具', 'category': '防具', 'quantity': 1,
                 'description': '', 'attributes': {}, 'qualityCode': 1101, 'equipmentPart': 'armor', 'locked': False},
                {'itemId': 42, 'name': '样例未知', 'category': '未分类', 'quantity': 1,
                 'description': '', 'attributes': {}},
            ]}
        if MODE == 'weekly-shop-and-feathers':
            result['inventory']['feathers'] = {'capacity': 60, 'used': int(selected == 3), 'rows': [
                {'itemId': 691000001, 'name': '样例羽毛', 'category': '羽毛', 'quantity': 2,
                 'description': '', 'attributes': {}, 'qualityCode': 1}
            ] if selected == 3 else []}
            result['inventory']['weeklyShopPurchases'] = {'120320007': 1} if selected == 3 else {'120320007': -1}
        if MODE == 'companion-inventory':
            if selected == 3:
                result['inventory']['pets'] = {'capacity': 12, 'used': 1, 'rows': [
                    {'speciesId': 2000100, 'name': '样例宠物', 'speciesName': '样例品种', 'level': 17,
                     'healthAptitude': 204, 'attackAptitude': 0, 'defenseAptitude': None}]}
                result['inventory']['mounts'] = {'capacity': 5, 'used': 0, 'rows': []}
            else:
                result['inventory']['pets'] = None
                result['inventory']['mounts'] = {'capacity': None, 'used': 1, 'rows': [
                    {'speciesId': 1000100, 'name': '样例坐骑', 'speciesName': '样例品种', 'level': None}]}
        if command == 'inventory-action':
            result['status'] = 'completed'
    if command=='alchemy':
        assert MODE=='alchemy-session' and selected is not None
        assert set(request)=={'id','command','operation'}
        if request['operation']=='resume':
            alchemy_done=False
            result=dict(status='playing',scoreKnown=False,score=0,water=2,cells=[0]*42,next=2,remainingMs=3500,rewardBefore=4)
        else:
            assert request['operation']=='finish' and not alchemy_done
            alchemy_done=True
            result=dict(status='ended',scoreKnown=True,score=5100,reward=28,water=0,cells=[],next=0,remainingMs=0)
    if command=='activity-resolve':
        assert MODE=='activity' and request['entranceId']==371149055
        result={'session':result,'mapId':2140 if request['variant']=='normal' else 2141}
    if command=='daily-prepare':
        assert MODE.startswith('prepared-') and selected is not None
        assert set(request)=={'id','command','executionId','kind','definitionId','values','options','settings'}
        assert request['kind']=='action' and request['definitionId']=='BTN-370062325' and request['values']=={}
        assert request['options']['count']==3 and request['options']['allowItems'] is True and request['options']['itemLimit']==3
        assert request['options']['petTeam']==['','',''] and request['options']['taskAction']=='complete'
        if MODE=='prepared-wrong-save':result['selectedRid']=None
        flow={'key':'prepared:'+request['executionId'],'name':'使用十个馒头','bindings':[{'kind':'action','definitionId':'BTN-370062325'}],
            'steps':[{'name':'synthetic step '+str(n),'route':'','body':{},'projection':'runtime','delayAfterMs':0} for n in range(2)]}
        if MODE=='prepared-wrong-key':flow['key']='prepared:wrong'
        if MODE=='prepared-wrong-name':flow['name']='wrong'
        if MODE=='prepared-route':flow['steps'][0]['route']='scene.arbitrary'
        if MODE=='prepared-null-steps':flow['steps']=None
        result={'session':result,'workflow':flow}
    if command=='wanted-overview':
        assert set(request)=={'id','command'}
        group=dict(group='normal',maximum=5,used=2,rows=[dict(id=10142,name='sample',known=True,target='sample',status='bad' if MODE=='prepared-wanted-invalid' else 'ready')])
        if MODE=='prepared-wanted-missing':del group['used']
        result={'session':result,'wanted':[group]}
    if command=='daily-overview':
        assert set(request)=={'id','command'}
        result={'session':result,'questQuota':dict(used=1,maximum=9 if MODE=='prepared-overview-invalid-quota' else 4),'quests':[{'required':2,'progress':3 if MODE=='prepared-overview-invalid-progress' else 2,'rewardId':70001,'id':-1 if MODE=='prepared-bad-overview' else 110001,'name':'synthetic quest','group':'side','accepted':True,'completed':True,'description':'synthetic description','target':'synthetic target'}]}
    if command=='daily-step':
        assert selected is not None and set(request)=={'id','command','runId','executionId','workflow','step'}
        assert request['workflow'] in ('time-gift','vip-daily','weekend-buff','grid-dice','liveness-recipe','liveness-shortcut') or MODE=='prepared-normal' and request['workflow']=='prepared:'+request['executionId']
        import uuid
        assert str(uuid.UUID(request['executionId']))==request['executionId']
        if MODE=='daily-wrong-save': result['selectedRid']=None
        status='rejected' if MODE=='daily-rejected' else 'uncertain' if MODE=='daily-unknown' else 'confirmed'
        result={'session':result,'daily':{'runId':request['runId'],'workflow':request['workflow'],'step':1 if MODE=='daily-wrong-step' else request['step'],'status':status,'code':None if status=='uncertain' else 500 if status=='rejected' else 200,'rewards':[] if status=='confirmed' else None}}
        if MODE=='daily-missing':del result['daily']['rewards']
    if command in ('material-begin','material-settle'):
        assert selected is not None
        if command == 'material-begin':
            assert request['mapId'] in (0,2085,2033,2057,2083,2084,2081,2029,2055,2087,2052,2092,2090,2089,2135,2136,2121,2139,2035,1014,2152,2164,2165,2156,2157,2161,2166,2173,2140,2141,2174,2175,2034,2054,2067,2080,2126,2146,2160,2147,2162,2155,2163,2158,2167,2150,2168,2024,2036,2037,2038,2043,2025,2049,2001,2004,2005,2006,2026,2028,2031,2032,2044,2045,2047,2048,2094,2095,2096,2097,2098,2099,2100,2101,2102,2103,2104,2105,2106,2107,2108,2109,2128,2129,2130,2131,7001,7002,7003,7004,7005,2112,2113,2114,2115,2123,2122,2124,2125,2142,2143,2144,2145,59,60,61,62,513,460,461,515,516,10260,10300,10350,10360,10390,10400,2068,6021,6002,6213,2007,9001,9002,9003,9004,9005,9006,9007,9008,9009,9011,9012,9013,9014,9015,9016,9017,9018,90001,90008,90012,1045) and type(request['doNotClear']) is bool and request['allowPointCurrency'] is MODE.startswith('points-')
            if request['mapId'] > 65: assert request['reserveStamina'] == 60
            if MODE == 'special-entrance': assert request['entranceId'] == 372446803 and request['mapId'] in (60,1045)
            if MODE == 'companion-entrance': assert request['mapId'] in {369432056: [2001, 2004, 2005, 2006], 369432057: [2026, 2028, 2031, 2032], 369432058: [2044, 2045, 2047, 2048], 369432059: [2094, 2095], 369432060: [2096, 2097], 369432061: [2098, 2099], 369432062: [2100, 2101], 369432063: [2102, 2103], 369432064: [2104, 2105], 369432065: [2106, 2107], 369432066: [2108, 2109], 369882464: [2128], 370182249: [2129], 370421539: [2130], 370421540: [2131], 369432386: [7001, 7002], 369432387: [7001, 7003], 369432388: [7001, 7004], 369432389: [7001, 7005], 369432395: [2112], 369432396: [2113], 369432397: [2114], 369432398: [2115], 369432400: [2123], 369432401: [2122], 369434256: [2124], 369644793: [2125], 371180171: [2142], 371210236: [2143], 371257959: [2144], 371300326: [2145]}[request['entranceId']]
            if MODE == 'guardian-ancient-forest': assert request['mapId'] in {369413928: [2034], 369413929: [2054], 369413930: [2067, 2080], 369413931: [2126], 371902876: [2146], 371902881: [2160], 371902877: [2147], 371962822: [2162], 371902878: [2155], 371992378: [2163], 371902879: [2158], 371992455: [2167], 371902880: [2150], 372022041: [2168], 369433331: [2024, 2036], 369433332: [2024, 2037], 369433333: [2024, 2038], 369433334: [2024, 2043], 369434166: [2025], 369434169: [2049]}[request['entranceId']]
            if MODE=='activity':
                assert request['entranceId'] in (369433449,371119356,369540338,369575154,369703727,369703744,369762882,369762899,369762913,369433508,370598923,370777550,371088642,369433509,371149055,371149108,371179537,371299709,371333512,371392572,372052359,371932642,371992399,372070188,372263364)
                assert request.get('allowActivityItems',False)==(request['mapId']==2139)
            if MODE.startswith('points-'):
                assert request['mapId']==2084 and request['entranceId']==369540338
                assert request['pointBudget']==500 and request['expectedPointCost']==100
            map_id = request['mapId']
        result={'session':result,'trial':{'runId':request['runId'],'status':'entered' if command == 'material-begin' else 'confirmed','error':None,'rewardRows':None,'mapId':map_id}}
        if MODE.startswith('points-') and MODE!='points-missing':
            trial=result['trial']
            trial['pointsSpent']=None if MODE=='points-unknown' else -1 if MODE=='points-negative' else 0 if MODE in ('points-zero','points-rejected') else 150 if MODE=='points-mismatch' else 100
            trial['pointStatus']='unknown' if MODE=='points-unknown' else 'mismatch' if MODE=='points-mismatch' else 'free' if MODE in ('points-rejected','points-false-free') else 'confirmed'
            if MODE=='points-rejected': trial['status']='rejected';trial['error']='PointBudgetExceeded'
        if command == 'material-settle' or MODE == 'premature-drops':
            if MODE in ('drop-details','partial-drops','bad-drop-count','duplicate-drops','premature-drops'):
                result['trial']['drops']=[{'itemId':102000015,'name':'桃木枝','quantity':0 if MODE == 'bad-drop-count' else 3}]
                if MODE == 'duplicate-drops': result['trial']['drops'] *= 2
            if MODE in ('partial-drops','partial-without-drops'):
                result['trial']['partialDropDetails']=True
    print(json.dumps({'id': rid + 1 if MODE == 'wrong-reply-id' else rid, 'ok': True, 'result': result}), flush=True)
""";
    }
}


