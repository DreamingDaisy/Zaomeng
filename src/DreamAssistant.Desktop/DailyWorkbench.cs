using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private IReadOnlyList<DailyPet> dailyPets=[];
    private GameResourceContext? dailyPetsContext;
    private bool HasDailyPetReadback=>AccountState.ResourceContext is {} context && dailyPetsContext==context;
    private bool CheckDailyTeam(TaskInstance task)
    {
        if(DailyExecutionCatalog.Definition(task)?.Operation!="pet-arena")return true;
        if(AccountState.ResourceContext is null){Notice("请先登录并进入存档。");return false;}
        if(!HasDailyPetReadback){Notice("请点击「读取宠物列表」，再选择当前存档的三只出战宠物。");return false;}
        var ids=task.Daily.PetTeam;
        if(ids.All(string.IsNullOrEmpty) && Enumerable.Range(1,3).All(n=>dailyPets.Count(p=>p.Name=="斗宠"+n)==1))return true;
        if(ids.Any(string.IsNullOrEmpty) || ids.Distinct().Count()!=3 || ids.Any(id=>!dailyPets.Any(p=>p.EntityId==id)))
        {Notice("请选择当前存档的三只不同宠物。留空仅适用于已有斗宠1、斗宠2、斗宠3命名队伍的存档。");return false;}
        return true;
    }
    private static string DailyHint(TaskInstance task)
    {
        var operation=DailyExecutionCatalog.Definition(task)?.Operation;
        if(task.DefinitionId=="RCP-001" || operation=="three-stars")return "完成福星、禄星和寿星三个小游戏，通关后结算。";
        if(DailyExecutionCatalog.IsSpiral(task.Kind,task.DefinitionId)) return "次数副本，不消耗体力。全组共用每日 5 次，转轮王另有每日 1 次限制。通关领奖，请预留背包格子。"+(operation=="spiral-five"?"依次挑战前五个目标，各一次。":"按所选目标和次数执行。");
        return operation switch {
            "dungeon-recipe"=>"按目标和阶数挑战，结算后记录材料和制作书。",
            "league-donate"=>"每次消耗 1,000 灵魂，为联盟增加贡献。",
            "secret-shop"=>"按神秘商店第一个摊位的商品和价格购买。点券支出受预算限制。",
            "learn"=>"按拜师天数和 VIP 等级选择花费灵魂的学艺档位。",
            "arena" or "pet-arena"=>"可以设置固定场次，或用完剩余免费次数。需要追加时，可单独开启点券并设置预算。",
            "maze"=>"按当期迷宫档期领取三份礼包。领取第二、三份前，各消耗 10,000 灵魂解除冷却。",
            "sailing"=>"航海寻宝每周最多领取 3 次。按周末限制，仅在周六、周日且当期活动开放时尝试；未开放直接跳过。",
            "spend-souls"=>"默认购买 200 次至臻之火，每次花费 500 万灵魂。可调整次数，请预留背包空间。",
            "bread"=>"每次使用 1 个馒头，默认 10 次。请先开启道具消耗并设置数量上限。",
            "time-reset"=>"在开放日重置时光之舟的挑战次数。",
            "forum"=>"打开官方论坛签到。首次使用请先在论坛网页登录。",
            "theme"=>"按本期主题的位置选择第 1 至第 4 关，第 4 关是主题币关。",
            "spiral-five"=>"依次挑战螺旋地狱的前五个目标，各一次。",
            "quest-wanted" or "quest-shenyu"=>"仅处理列表中指定编号的悬赏。执行前重新查询，列表可能更新。若编号消失、类别不符或次数已用完，不改做其他任务。",
            "wanted" or "wanted-shenyu"=>"按类型接取可用悬赏，完成挑战后交付。",
            "eliminate"=>"自动选择消除组合，每轮最多 50 步。",
            var x when x?.StartsWith("dice-")==true=>"开启道具消耗后，可使用所选类型的骰子。",
            "fishing"=>"按顺序进行三种垂钓。使用鱼饵前，请开启道具消耗并设置数量上限。",
            var x when x?.StartsWith("league-")==true=>"优先免费领取。开启贡献消耗后，每次额外领取花费 10 贡献。",
            _=>"运行结果会保存到「运行记录」。"
        };
    }

    private void BuildDailyOptions(StackPanel panel,TaskInstance task,Action changed)
    {
        var definition=DailyExecutionCatalog.Definition(task);
        if(definition is null)
        { panel.Children.Add(Text("按顺序领取免费奖励。",12,false,"MutedBrush"));return; }
        string op=definition.Operation;var options=task.Daily;var settings=task.Settings;
        var hint=Text(DailyHint(task),12,false,"AccentBrush");hint.Margin=new(0,12,0,16);panel.Children.Add(hint);
        if(task.Kind=="quest")
        {
            var action=new ComboBox { ItemsSource=new[]{"接取并完成后交付","仅接取","仅交付已完成任务"},SelectedIndex=Array.IndexOf(new[]{"complete","accept","claim"},options.TaskAction) };
            action.SelectionChanged+=(_,_)=>{if(action.SelectedIndex>=0){options.TaskAction=new[]{"complete","accept","claim"}[action.SelectedIndex];changed();}};
            panel.Children.Add(Field("任务操作",action));
        }
        if(op is "arena" or "pet-arena")
        {
            var mode=new ComboBox { ItemsSource=new[]{"固定次数","按当前剩余免费次数"},SelectedIndex=options.ChallengeCountMode=="available"?1:0 };
            mode.SelectionChanged+=(_,_)=>{options.ChallengeCountMode=mode.SelectedIndex==1?"available":"fixed";changed();};panel.Children.Add(Field("挑战次数方式",mode));
        }
        if(op!="dungeon-recipe" && op is not ("three-stars" or "spiral-five" or "rescue-npc" or "fish-notes" or "fishing" or "summer-points" or "forum" or "time-reset") && !op.StartsWith("wanted") && !op.StartsWith("quest-") && !task.Values.ContainsKey("count"))
            panel.Children.Add(Field(op is "arena" or "pet-arena"?"计划次数（仅固定次数时生效）":"计划次数",NumberEditor(options.Count,task.InstanceId+".daily.count",v=>{ options.Count=v;changed(); },trackDirty:false)));
        if(op=="pet-arena")
        {
            var teams=new List<FrameworkElement>();var selectors=new List<ComboBox>();
            for(int n=0;n<3;n++)
            {
                int index=n;var input=new ComboBox { ItemsSource=HasDailyPetReadback?dailyPets:[],SelectedValuePath="EntityId",SelectedValue=options.PetTeam[n] };
                input.SelectionChanged+=(_,_)=>{if(input.SelectedItem is DailyPet pet){options.PetTeam[index]=pet.EntityId;changed();}};
                selectors.Add(input);teams.Add(Field("出战宠物 "+(n+1),input));
            }
            panel.Children.Add(FormGrid(teams,3));
            var petStatus=Text("请选择三只出战宠物。留空时会使用名为「斗宠1」「斗宠2」「斗宠3」的宠物。",11,false,"MutedBrush");panel.Children.Add(petStatus);
            var load=Button("读取宠物列表",()=>{});load.Click+=async(_,_)=>{
                if(captureDirectory is not null)return;
                if(materialTrialActive || readingResources || AccountState.Account is not {} account || AccountState.ResourceContext is not {} context){petStatus.Text="请先登录并进入存档。";return;}
                load.IsEnabled=false;
                try
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    var pets=await accountAdapter.ReadDailyPetsAsync(account,context.Save,timeout.Token);if(AccountState.ResourceContext!=context)return;
                    dailyPets=pets;dailyPetsContext=context;
                    if(options.PetTeam.All(string.IsNullOrEmpty) && Enumerable.Range(1,3).All(n=>pets.Count(p=>p.Name=="斗宠"+n)==1))
                    { options.PetTeam=Enumerable.Range(1,3).Select(n=>pets.Single(p=>p.Name=="斗宠"+n).EntityId).ToArray();changed(); }
                    for(int n=0;n<selectors.Count;n++){selectors[n].ItemsSource=pets;selectors[n].SelectedValue=options.PetTeam[n];}
                    petStatus.Text=$"已读取 {pets.Count} 只宠物。"+(options.PetTeam.All(string.IsNullOrEmpty)?"请在上方选择三只不同的宠物。":"请核对上方三只出战宠物。");
                }
                catch(Exception ex) when(ex is IOException or InvalidOperationException or OperationCanceledException){petStatus.Text="宠物列表读取失败。请同步存档后再试。";}
                finally{load.IsEnabled=true;}
            };load.Loaded+=(_,_)=>{if(captureDirectory is null && !HasDailyPetReadback && AccountState.ResourceContext is not null && !materialTrialActive && !readingResources)load.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));};load.Margin=new(0,10,0,16);panel.Children.Add(load);
        }
        StackPanel destination=panel;
        void Toggle(string label,bool initial,Action<bool> set)
        {
            var box=new CheckBox { Content=label,IsChecked=initial,Margin=new(0,8,0,10) };
            box.Click+=(_,_)=>{set(box.IsChecked==true);changed();};destination.Children.Add(box);
        }
        bool battle=op is "dungeon-recipe" or "theme" or "three-stars" or "spiral-five" or "rescue-npc";
        if(battle && !DailyExecutionCatalog.IsSpiral(task.Kind,task.DefinitionId))
        {
            if(task.DefinitionId!="RCP-001" && op!="three-stars")
                Toggle("不通关",settings.DoNotClear,v=>settings.DoNotClear=v);
            panel.Children.Add(Field("保留体力",NumberEditor(settings.ReserveStamina,task.InstanceId+".daily.reserve",v=>{settings.ReserveStamina=v;changed();},0,false)));
        }
        if(op is "arena" or "pet-arena")
            panel.Children.Add(Field("场次间隔 ms",NumberEditor(settings.BetweenRoundsMs,task.InstanceId+".daily.between",v=>{settings.BetweenRoundsMs=v;changed();},0,false)));
        else panel.Children.Add(FormGrid([
            Field("结算间隔 ms",NumberEditor(settings.SettlementDelayMs,task.InstanceId+".daily.settlement",v=>{settings.SettlementDelayMs=v;changed();},1,false)),
            Field("步骤间等待 ms",NumberEditor(settings.BetweenRoundsMs,task.InstanceId+".daily.between",v=>{settings.BetweenRoundsMs=v;changed();},0,false))]));
        var budgets=new StackPanel();destination=budgets;
        Toggle("允许使用点券",settings.AllowPointCurrency,v=>settings.AllowPointCurrency=v);
        budgets.Children.Add(Field("本项点券上限",NumberEditor(settings.PointBudget,task.InstanceId+".daily.points",v=>{settings.PointBudget=v;changed();},0,false)));
        Toggle("允许消耗道具",options.AllowItems,v=>options.AllowItems=v);
        budgets.Children.Add(Field("道具消耗数量上限",NumberEditor(options.ItemLimit,task.InstanceId+".daily.items",v=>{options.ItemLimit=v;changed();},0,false)));
        Toggle("允许消耗联盟贡献",options.AllowContribution,v=>options.AllowContribution=v);
        budgets.Children.Add(Field("贡献消耗上限",NumberEditor(options.ContributionBudget,task.InstanceId+".daily.contribution",v=>{options.ContributionBudget=v;changed();},0,false)));
        var policy=new ComboBox { ItemsSource=new[]{"跳过当前任务，继续下一项","停止整份方案"},SelectedIndex=settings.OnInsufficient=="stop"?1:0 };
        policy.SelectionChanged+=(_,_)=>{settings.OnInsufficient=policy.SelectedIndex==1?"stop":"skip";changed();};budgets.Children.Add(Field("资源或消耗权限不足时",policy));
        panel.Children.Add(new Expander { Header="消耗与预算",Content=budgets,IsExpanded=settings.AllowPointCurrency || options.AllowItems || options.AllowContribution,Margin=new(0,8,0,16) });
        destination=panel;
        if(task.DefinitionId=="RCP-019")Toggle("每次挑战后分解白、蓝、紫品质羽毛",options.DisassembleFeathers,v=>options.DisassembleFeathers=v);
        if(op=="three-stars")Toggle("挑战前提升福禄寿难度",options.UpgradeDifficulty,v=>options.UpgradeDifficulty=v);
    }

    private void EditDailyOperation(TaskInstance source,bool runDirect)
    {
        if(!EditsValid())return;
        var task=source.Copy();task.Enabled=true;var dialog=new AppDialog(this,"配置任务 · "+TaskLabel(task),740);
        BuildDailyOptions(dialog.Body,task,()=>{});
        dialog.AddAction("取消",DialogChoice.Cancel);
        void Finish(DialogChoice choice){ if(!EditsValid() || choice==DialogChoice.Secondary && !CheckDailyTeam(task))return;validator.RequireValid(new RoutinePlan { Tasks=[task] });dialog.Finish(choice); }
        var join=Button("加入执行方案",()=>Finish(DialogChoice.Primary),!runDirect);dialog.Actions.Children.Add(join);
        var run=Button("单独启动",()=>Finish(DialogChoice.Secondary),runDirect);dialog.Actions.Children.Add(run);
        dialog.ShowDialog();inputErrors.RemoveWhere(k=>k.StartsWith(task.InstanceId.ToString(),StringComparison.Ordinal));
        if(dialog.Choice==DialogChoice.Primary)AddToCurrentPlan(task);
        else if(dialog.Choice==DialogChoice.Secondary)StartStandalone(task);
    }

    private async Task ShowQuestTasksAsync(string group)
    {
        if(captureDirectory is not null)return;
        if(materialTrialActive || readingResources || AccountState.Busy || AccountState.Account is not { } account || AccountState.ResourceContext is not { } context)
        {Notice("进入存档后可读取任务。若有操作正在进行，请完成后再试。");return;}
        readingResources=true;
        RefreshMaterialIndicators();
        QuestOverview board;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            board=await accountAdapter.ReadQuestOverviewAsync(account,context.Save,timeout.Token);
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
        {if(!accountUiClosed)Notice("本次任务列表未能核对，请同步资源后重新读取。");return;}
        finally {readingResources=false;if(!accountUiClosed)RefreshMaterialIndicators();}
        if(!accountUiClosed && AccountState.ResourceContext==context)
            ShowQuestBoard(group,board,context);
    }

    private void ShowQuestBoard(string group,QuestOverview board,GameResourceContext? context,Dictionary<int,QuestSample>? preview=null)
    {
        Dictionary<int,QuestSample> samples=captureDirectory!=null && preview!=null ? preview : [];
        string note="配置奖励来自本地资料，实际以交付回执为准。上次交付仅列同一存档收到的物品，不含战斗掉落。";
        if(context!=null && context==AccountState.ResourceContext)
        {
            try { samples=QuestReceipt.Latest(board,context.Save,ExecutionJournal.Read()); }
            catch(Exception ex) when(ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
            { note="历史交付记录读取失败。仍可查看配置奖励编号。"; }
        }
        var dialog=new AppDialog(this,group=="daily"?"日常任务列表":"支线任务列表",840);
        var search=new TextBox {Tag="搜索任务、目标、地点、奖励或编号",MaxLength=96};
        var filter=new ComboBox {ItemsSource=new[]{"全部状态","可交付","已接取，未完成","未接取","已有部分进度","进度待核"},SelectedIndex=0};
        dialog.Body.Children.Add(FormGrid([search,filter]));
        var tally=Text("",13,true,"AccentBrush");tally.Margin=new(0,10,0,8);
        dialog.Body.Children.Add(tally);
        dialog.Body.Children.Add(AppDialog.Label(note+" 右键任务可查看当前操作。"));
        var items=new StackPanel();
        var viewport=Scroll(items);viewport.Height=Math.Min(465,Math.Max(180,SystemParameters.WorkArea.Height-390));
        dialog.Body.Children.Add(viewport);
        bool SameSave()=>context!=null && AccountState.ResourceContext==context && CanReadInventory && captureDirectory==null && !readOnlyUseBuild;
        void Draw()
        {
            items.Children.Clear();
            var visible=board.Filter(group,search.Text,filter.SelectedIndex,samples).ToArray();
            tally.Text=$"显示 {visible.Length} 项 · 可交付 {visible.Count(r=>r.Completed)} 项";
            if(group=="daily")tally.Text+=board.Quota is {} quota ?
                $" · 今日已交付 {quota.Used} 次 · 预计剩余 {quota.Remaining}/{quota.Maximum} 次" :
                " · 今日剩余次数未核实";
            foreach(var row in visible)
            {
                var body=new StackPanel();
                body.Children.Add(Text($"{row.Name} · {row.Id} · {row.StateLabel}",15,true));
                body.Children.Add(Text(row.Description.Replace("<br>","\n"),12,false,"MutedBrush"));
                var reward=row.RewardId is int id ? $"奖励编号 {id}" : "奖励待核";
                body.Children.Add(Text($"目标  {row.Target}  ·  {reward}",12,true));
                if(QuestReward.For(row) is {} prize)
                {
                    body.Children.Add(Text(prize.Place(row.Manual),13,true));
                    var rewardText=Text(prize.Label,13,true,"AccentBrush");
                    if(prize.Items.Length>0)rewardText.ToolTip=string.Join("\n",prize.Items.Select(p=>$"{p.Name}  #{p.Id}"));
                    body.Children.Add(rewardText);
                }
                if(samples.TryGetValue(row.Id,out var sample))body.Children.Add(Text(sample.Label,13,true,"AccentBrush"));
                if(row.Required!=null)body.Children.Add(Text(row.ProgressText,13,true,"AccentBrush"));
                if(row.NeedsProgressCheck)body.Children.Add(Text("请先重新读取任务进度，避免重复挑战。",12,false,"MutedBrush"));
                else if(row.Manual && !row.Completed)body.Children.Add(Text("此项需在游戏内完成，完成后重新读取并交付。",12,false,"AccentBrush"));
                void Submit(string action)
                {
                    if(!SameSave()) { Notice("当前存档已变化或正在执行，请重新读取任务。");return; }
                    dialog.Finish(DialogChoice.Primary);
                    StartStandalone(row.Draft(action));
                }
                var tools=new WrapPanel {Margin=new(0,10,0,0)};
                var accept=Button("接取",()=>Submit("accept"));accept.IsEnabled=SameSave() && !row.Accepted;
                var claim=Button("交付",()=>Submit("claim"));claim.IsEnabled=SameSave() && row.Completed;
                tools.Children.Add(accept);tools.Children.Add(claim);
                if(row.CanComplete)
                {
                    var run=Button("启动功能",()=>{
                        if(!SameSave())return;
                        dialog.Finish(DialogChoice.Primary);EditDailyOperation(row.Draft("complete"),true);
                    },true);
                    run.IsEnabled=SameSave();tools.Children.Add(run);
                }
                var add=Button("加入方案",()=>{
                    if(captureDirectory!=null || context==null || AccountState.ResourceContext!=context)return;
                    dialog.Finish(DialogChoice.Primary);
                    if(row.Manual)AddToCurrentPlan(row.Draft(row.Completed?"claim":"accept"));
                    else EditDailyOperation(row.Draft("complete"),false);
                });
                add.IsEnabled=context!=null && !row.NeedsProgressCheck && (!row.Manual || !row.Accepted || row.Completed) && Plan.Tasks.Count<500;
                if(row.Manual)add.Content=row.Completed?"加入交付":"加入接取";
                tools.Children.Add(add);body.Children.Add(tools);
                var card=Card(body);card.Margin=new(0,8,0,0);items.Children.Add(card);
                var menu=new ContextMenu();
                menu.Items.Add(new MenuItem {Header=$"{row.Name} · #{row.Id}",IsEnabled=false});
                foreach(Button operation in tools.Children)
                {
                    var command=new MenuItem {Header=operation.Content};
                    command.SetBinding(MenuItem.IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled"){Source=operation});
                    command.Click+=(_,_)=>{
                        if(operation.IsEnabled && dialog.IsVisible && card.IsVisible)
                            operation.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    };
                    menu.Items.Add(command);
                }
                card.ContextMenu=menu;
            }
            if(visible.Length==0)items.Children.Add(AppDialog.Label("当前没有符合条件的任务。"));
            viewport.ScrollToTop();
        }
        search.TextChanged+=(_,_)=>Draw();filter.SelectionChanged+=(_,_)=>Draw();
        Draw();dialog.AddAction("关闭",DialogChoice.Cancel);dialog.ShowDialog();
    }
}
