using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private string shopCategoryId = "souls";
    private string shopSearch = "";
    private uint? selectedShopOffer;
    private bool shopHideClosedConfig;
    private uint shopItemFilter;
    private int shopAvailability;
    private sealed record ShopProduct(uint Id,string Label)
    {
        public override string ToString()=>Label;
    }
    private readonly Dictionary<uint, string> shopBudgets = [];
    private bool exchanging, stopExchange;
    private string exchangeProgress = "";

    private AppDialog ShopQuantityDialog(ShopOffer offer,ShopCategory shop,GameInventoryReadback? inventory,
        Func<bool> stillSelected,Action<int> setCount)
    {
        var dialog=new AppDialog(this,"购买数量 · "+shop.Name);
        dialog.Body.Children.Add(AppDialog.Label($"{offer.Name} · 商品 #{offer.Id} · 物品 #{offer.ItemId}",15));
        dialog.Body.Children.Add(AppDialog.Label($"每份 {offer.Quantity:N0} 件 · 每份 {offer.Price:N0} {shop.Currency}"));
        var quantity=new TextBox {Text="1",MaxLength=8,Margin=new(0,6,0,8)};
        AutomationProperties.SetName(quantity,"购买份数");
        dialog.Body.Children.Add(Field("购买份数",quantity));
        var totals=AppDialog.Label("");
        var balance=shop.Balance(inventory);
        var limits=AppDialog.Label((balance is long amount ? $"余额 {amount:N0} {shop.Currency}" : "余额未读取")+
            (offer.PurchaseLimit is int cap ? $" · 限购 {cap:N0} 份" : "")+
            (offer.WeeklyLimit!=null ? $" · 本周剩余 {offer.RemainingThisWeek(inventory)?.ToString("N0")??"未读取"} 份" : ""));
        var note=AppDialog.Label("");
        dialog.Body.Children.Add(totals);
        dialog.Body.Children.Add(limits);
        dialog.Body.Children.Add(note);
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var apply=dialog.AddAction("填入预算",DialogChoice.Secondary);
        var next=dialog.AddAction("下一步核对",DialogChoice.Primary,primary:true);
        void Recalculate()
        {
            next.IsEnabled=apply.IsEnabled=false;
            setCount(0);
            totals.Text="";
            if(!int.TryParse(quantity.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var count) ||
                count is <1 or >ShopPreviewCatalog.MaxBudgetBundles)
            {
                note.Text=$"请输入 1 至 {ShopPreviewCatalog.MaxBudgetBundles} 的整数份数。";
                return;
            }
            var budget=offer.Preview(count,balance);
            totals.Text=$"共 {budget.Items:N0} 件 · 预计扣除 {budget.Cost:N0} {shop.Currency}"+
                (budget.Shortfall is >0 ? $" · 还缺 {budget.Shortfall:N0} {shop.Currency}" : "");
            if(!stillSelected() || offer.Shop!=shop.Id){note.Text="所选商品已变化，请重新选择。";return;}
            setCount(count);
            apply.IsEnabled=true;
            var blocker=offer.ExchangeBlocker(inventory,count,DateTimeOffset.UtcNow);
            next.IsEnabled=captureDirectory==null && CanActInventory && ReferenceEquals(CurrentInventoryView,inventory) && blocker==null;
            note.Text=blocker??(next.IsEnabled?"下一步将核对商品与扣款，确认后才会兑换。":"仅可预览预算，请重新读取当前存档背包。");
        }
        quantity.TextChanged+=(_,_)=>Recalculate();
        dialog.ContentRendered+=(_,_)=>{quantity.Focus();quantity.SelectAll();};
        Recalculate();
        return dialog;
    }

    private async Task ExchangeAsync(ShopOffer offer, ShopCategory shop, GameInventoryReadback? initial, int count)
    {
        if (!CanActInventory || initial == null || !ReferenceEquals(CurrentInventoryView, initial) ||
            AccountState.Account is not { } account || AccountState.ResourceContext is not { } context ||
            initial.Save != context.Save || offer.ExchangeBlocker(initial, count, DateTimeOffset.UtcNow) != null) return;
        var budget = offer.Preview(count, shop.Balance(initial));
        var dialog = new AppDialog(this, $"确认兑换 · {shop.Name}");
        dialog.Body.Children.Add(AppDialog.Label($"{offer.Name} · 商品 #{offer.Id} · 物品 #{offer.ItemId}\n" +
            $"{count:N0} 份，共 {budget.Items:N0} 件。每份 {offer.Price:N0} {shop.Currency}，预计扣除 {budget.Cost:N0} {shop.Currency}。\n" +
            "依据本地价目表逐份兑换，服务端实际扣款可能不同。每份完成后核对余额与到账，异常时停止。已兑换的份数无法撤销。"));
        dialog.AddAction("取消", DialogChoice.Cancel, isDefault: true);
        dialog.AddAction("确认兑换", DialogChoice.Primary, primary: true);
        dialog.ShowDialog();
        if (dialog.Choice != DialogChoice.Primary || !CanActInventory || AccountState.ResourceContext != context ||
            !ReferenceEquals(CurrentInventoryView, initial)) return;

        int done = 0;
        string reason = "已停止";
        var view = initial;
        stopExchange = false;
        exchanging = readingResources = inventoryOperationPending = true;
        inventoryError = inventoryMessage = null;
        try
        {
            RefreshMaterialIndicators();
            while (done < count && !stopExchange && !accountUiClosed && AccountState.ResourceContext == context)
            {
                if (offer.ExchangeBlocker(view, count - done, DateTimeOffset.UtcNow) is string blocked)
                { reason = blocked; break; }
                exchangeProgress = $"{offer.Name} · 已确认 {done}/{count} 份，正在核对第 {done + 1} 份";
                if (IsInventoryReadbackPage) RenderPage();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var reply = await accountAdapter.ApplyInventoryActionAsync(account, context.Save, view.ShopKeys![offer.Id], timeout.Token);
                if (accountUiClosed || AccountState.ResourceContext != context) return;
                inventoryReadback = reply.Inventory;
                if (reply.Status != "completed" || reply.Inventory is not { } next || next.Save != context.Save ||
                    shop.Balance(next) != shop.Balance(view) - offer.Price)
                {
                    reason = reply.Status switch {
                        "stale" => "背包、余额或限购已变化，请刷新",
                        "rejected" => "游戏拒绝兑换，请核对实际在售条件",
                        "not-sent" => "未提交，请重新进档",
                        _ => "本份结果未确认，请刷新核对，避免重复兑换"
                    };
                    inventoryRefreshNeeded = true;
                    break;
                }
                done++;
                view = next;
                if (next.Souls is long balance && shop.Id == "souls")
                {
                    var updated = AccountState.Resources?.Observations.ToDictionary(k => k.Key, v => v.Value) ?? [];
                    updated["souls"] = new(balance, next.ObservedAt);
                    accountSession.TryUpdateResources(context, updated);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
        {
            if (AccountState.ResourceContext == context) inventoryRefreshNeeded = true;
            reason = "本份结果未确认，请刷新核对，避免重复兑换";
        }
        finally
        {
            exchanging = readingResources = inventoryOperationPending = false;
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                inventoryMessage = $"{offer.Name} · 确认兑换 {done}/{count} 份，已核对扣款 {done * (decimal)offer.Price:N0} {shop.Currency}" +
                    (done == count ? "。" : $"。{reason}。");
                LogLocal(inventoryMessage, done != count);
                RefreshAccountIndicators();
                if (IsInventoryReadbackPage) RenderPage();
            }
        }
    }

    private UIElement BuildShopPreviewPane()
    {
        inventoryPageContext = AccountState.ResourceContext;
        RefreshInventoryAccess();
        return BuildShopPreviewBrowser(CurrentInventoryView, DateTimeOffset.UtcNow);
    }

    private UIElement BuildShopPreviewBrowser(GameInventoryReadback? inventory, DateTimeOffset now)
    {
        var category = new ComboBox
        {
            ItemsSource = ShopPreviewCatalog.Categories,
            DisplayMemberPath = nameof(ShopCategory.Name),
            SelectedValuePath = nameof(ShopCategory.Id),
            SelectedValue = shopCategoryId
        };
        AutomationProperties.SetName(category, "商城类型");
        var search = new TextBox { Text = shopSearch, Tag = "搜索商品、编号、类型或说明", MaxLength = 96 };
        UiProps.SetIconData(search, UiProps.Search);
        AutomationProperties.SetName(search, "搜索商品");
        var hideClosed = new CheckBox
        {
            Content = "隐藏未上架、过期和关闭项",
            ToolTip = "按商品资料中的上架时间筛选。",
            IsChecked = shopHideClosedConfig,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var product=new ComboBox {IsTextSearchEnabled=true,MaxDropDownHeight=360,Margin=new(0,0,0,8)};
        AutomationProperties.SetName(product,"兑换物品");
        var statusFilter=new ComboBox {ItemsSource=new[]{"全部兑换条件","本次可提交 1 份","有每周限购","本周已购满","同物品多档商品"},
            SelectedIndex=shopAvailability,Margin=new(0,0,0,8)};
        AutomationProperties.SetName(statusFilter,"兑换条件");
        bool updatingProducts=false;
        void Products()
        {
            if (category.SelectedItem is not ShopCategory shop) return;
            updatingProducts=true;
            var choices=ShopPreviewCatalog.Offers.Where(o=>o.Shop==shop.Id).GroupBy(o=>o.ItemId)
                .Select(g=>new ShopProduct(g.Key,$"{g.First().Name} · {g.Key}"+(g.Count()>1 ? $" · {g.Count()} 档" : "")))
                .Prepend(new(0,"全部物品")).ToArray();
            product.ItemsSource=choices;
            product.SelectedItem=choices.FirstOrDefault(p=>p.Id==shopItemFilter)??choices[0];
            updatingProducts=false;
        }
        Products();
        var count = MonoText("", 12, true, "AccentBrush");
        var badge = Pill(count);
        badge.Margin = new Thickness(0, 10, 0, 8);
        var list = new ListBox { ItemContainerStyle = Resource<Style>("SpacedListItem") };
        AutomationProperties.SetName(list, "商城商品列表");
        list.ItemTemplate = Resource<DataTemplate>("OfferRow");
        var browse = new DockPanel();
        var filters = new StackPanel();
        category.Margin = new Thickness(0, 0, 0, 8);
        var offerNumber=new ComboBox { DisplayMemberPath=nameof(ShopOffer.Id),IsTextSearchEnabled=true,
            MaxDropDownHeight=360,Width=96,Margin=new(8,0,0,8),ToolTip="商品编号 · 与下方筛选结果逐项对应，输入编号可定位具体档位" };
        AutomationProperties.SetName(offerNumber,"商城商品编号");
        var shopRow=new DockPanel();
        DockPanel.SetDock(offerNumber,Dock.Right);
        shopRow.Children.Add(offerNumber);
        shopRow.Children.Add(category);
        filters.Children.Add(shopRow);
        filters.Children.Add(product);
        filters.Children.Add(statusFilter);
        filters.Children.Add(search);
        filters.Children.Add(hideClosed);
        filters.Children.Add(badge);
        DockPanel.SetDock(filters, Dock.Top);
        browse.Children.Add(filters);
        browse.Children.Add(list);

        var details = new StackPanel();
        var columns = WorkbenchSplit(browse, details, new GridLength(290));
        var toolbar = new StackPanel();
        var profile=state.ActiveProfile;
        var pictureBar=new WrapPanel();
        var showIcons=new CheckBox {Content="加载道具图片",IsChecked=profile.LoadShopIcons,
            VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,10,0)};
        var browseIcons=Button("选择图片目录",()=>{});
        browseIcons.Padding=new(8,4,8,4);
        pictureBar.Children.Add(showIcons);
        pictureBar.Children.Add(browseIcons);
        var updated=MonoText($"商品资料更新于 {ShopPreviewCatalog.SourceDate:yyyy-MM-dd} · 右键查看商品说明");
        updated.VerticalAlignment=VerticalAlignment.Center;
        pictureBar.Children.Add(updated);
        toolbar.Children.Add(pictureBar);
        void Pictures()
        {
            string folder=itemIconFolder??Path.Combine(store.DirectoryPath,"ItemIcons");
            browseIcons.IsEnabled=showIcons.IsChecked==true;
            showIcons.ToolTip=$"本地图片目录 {folder}，先读取物品编号.png，再按资源编号查找 resource、prop、assets/icon/prop 或所选目录中的 PNG。缺图时显示分类图标。";
            list.Tag=browseIcons.IsEnabled ? PicturesFor(folder) : null;
        }
        showIcons.Click+=(_,_)=>{
            profile.LoadShopIcons=showIcons.IsChecked==true;
            Pictures();
            MarkDirty();
        };
        browseIcons.Click+=(_,_)=>{
            if(captureDirectory!=null)return;
            var picker=new Microsoft.Win32.OpenFolderDialog {Title="选择道具图片目录（物品编号.png，与背包共用，本次运行有效）"};
            if(picker.ShowDialog(this)!=true)return;
            if(!ItemPictures.Local(picker.FolderName)){Notice("请选择本机磁盘上的图片目录。");return;}
            itemIconFolder=picker.FolderName;
            Pictures();
        };
        Pictures();
        var menu=new ContextMenu();
        var info=new MenuItem {Header="查看商品说明"};
        var similar=new MenuItem {Header="查看同物品各档"};
        menu.Items.Add(info);menu.Items.Add(similar);
        if(!readOnlyUseBuild)
        {
            var purchase=new MenuItem {Header="购买…"};
            menu.Items.Add(purchase);
            purchase.Click+=async (_,_)=>{
                if(exchanging || list.SelectedItem is not ShopOffer offer ||
                    category.SelectedItem is not ShopCategory shop || offer.Shop!=shop.Id)return;
                bool Selected()=>list.IsVisible && ReferenceEquals(list.SelectedItem,offer) &&
                    ReferenceEquals(category.SelectedItem,shop);
                int requested=0;
                var dialog=ShopQuantityDialog(offer,shop,inventory,Selected,n=>requested=n);
                dialog.ShowDialog();
                if(requested<=0 || !Selected())return;
                if(dialog.Choice==DialogChoice.Secondary)
                {
                    shopBudgets[offer.Id]=requested.ToString(CultureInfo.InvariantCulture);
                    ShowSelected();
                }
                else if(dialog.Choice==DialogChoice.Primary && captureDirectory==null)
                    await ExchangeAsync(offer,shop,inventory,requested);
            };
        }
        AttachRowMenu(list,menu);
        info.Click+=(_,_)=>{
            if(list.SelectedItem is not ShopOffer offer || category.SelectedItem is not ShopCategory shop)return;
            var dialog=new AppDialog(this,"商品说明 · "+offer.Name);
            dialog.Body.Children.Add(AppDialog.Label($"{shop.Name} · {offer.Category} · 商品 #{offer.Id} · 物品 #{offer.ItemId} · 图片资源 #{offer.IconId}\n"+
                $"每份 {offer.Quantity:N0} 件 · {offer.Price:N0} {shop.Currency}\n\n{offer.Description}"));
            dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
            dialog.ShowDialog();
        };
        similar.Click+=(_,_)=>{
            if(list.SelectedItem is not ShopOffer offer)return;
            statusFilter.SelectedIndex=0;
            search.Text="";
            hideClosed.IsChecked=false;
            product.SelectedItem=product.Items.Cast<ShopProduct>().Single(p=>p.Id==offer.ItemId);
            list.SelectedItem=offer;
            list.ScrollIntoView(offer);
        };
        if (exchanging || inventoryMessage != null)
            toolbar.Children.Add(Text(exchanging ? exchangeProgress : inventoryMessage!, 12, true));
        if (!exchanging && (readingResources || inventoryError is not null || inventoryRefreshNeeded))
        {
            string status = readingResources ? "正在读取当前存档…" : inventoryError ?? "刷新背包后可核对货币余额。";
            toolbar.Children.Add(Text(status, 12, false, inventoryError is null ? "MutedBrush" : "ErrorBrush"));
        }

        var panel = InventorySurface(toolbar, columns);

        void ShowSelected()
        {
            details.Children.Clear();
            if (list.SelectedItem is not ShopOffer offer || category.SelectedItem is not ShopCategory shop)
            {
                details.Children.Add(Text(shopAvailability is 1 or 3 && (inventory==null || inventoryRefreshNeeded)
                    ? "请进入存档并刷新背包后核对兑换条件。" : "没有匹配的商品。", 13, false, "MutedBrush"));
                return;
            }

            selectedShopOffer = offer.Id;
            var hero = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
            hero.Margin = new Thickness(0, 3, 0, 20);
            var identity = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            identity.Children.Add(Text(offer.Name, 20, true));
            var meta = MonoText($"每份 {offer.Quantity:N0} 件 · 商品编号 {offer.Id} · 物品编号 {offer.ItemId}");
            meta.Margin = new Thickness(0, 6, 0, 0);
            identity.Children.Add(meta);
            Add(hero, identity, 0);
            var pricing = new StackPanel();
            var price = MonoText($"每份 {offer.Price:N0} {shop.Currency}", 18, true, "AccentBrush");
            price.TextAlignment = TextAlignment.Right;
            pricing.Children.Add(price);
            long? balance = shop.Balance(inventory);
            var balanceLine = MonoText(balance is long amount ? $"当前持有 {amount:N0} {shop.Currency}" : $"{shop.Currency}余额未读取");
            balanceLine.TextAlignment = TextAlignment.Right;
            balanceLine.Margin = new Thickness(0, 6, 0, 0);
            pricing.Children.Add(balanceLine);
            Add(hero, pricing, 1);
            details.Children.Add(hero);
            var description=Text($"{offer.Category} · {offer.Description}",13,false,"MutedBrush");
            description.Margin=new(0,0,0,10);
            details.Children.Add(description);
            var alternatives=ShopPreviewCatalog.Offers.Where(o=>o.Shop==shop.Id && o.ItemId==offer.ItemId).ToArray();
            if (alternatives.Length>1)
            {
                var comparison=Text($"此物品共 {alternatives.Length} 档 · 当前每件约 {(decimal)offer.Price/offer.Quantity:N2} {shop.Currency}。各档分别计算，兑换前请核对商品编号。",12,false,"MutedBrush");
                comparison.Margin=new(0,0,0,10);
                details.Children.Add(comparison);
            }
            int? weeklyRemaining = offer.RemainingThisWeek(inventory);
            AddBudget(offer, shop, balance, weeklyRemaining);

            var sections = new List<Border>();
            var labels = new List<string>();
            if (offer.PurchaseLimit is int purchase) labels.Add($"限购 {purchase:N0} 份");
            if (offer.WeeklyLimit is int weekly)
            {
                labels.Add($"每周限购 {weekly:N0} 份");
                labels.Add(weeklyRemaining is int remaining ? $"本周剩余 {remaining:N0} 份（更新于 {inventory!.ObservedAt.ToLocalTime():HH:mm}）" : "本周剩余未读取");
            }
            sections.Add(ShopSection("限购", labels.Count == 0 ? "商品资料未列出限购" : string.Join(" · ", labels)));

            var window = offer.WindowAt(now) switch
            {
                ShopWindowStatus.Expired => "已过资料所列下架时间",
                ShopWindowStatus.Scheduled => "未到资料所列上架时间",
                ShopWindowStatus.WithinWindow => "在资料所列上架时段内",
                ShopWindowStatus.Closed => "商品资料标记为关闭",
                _ => "商品资料未列出上架时段"
            };
            var times = new List<string> { window };
            if (offer.StartsAt is { } start) times.Add($"配置上架 {start:yyyy-MM-dd HH:mm:ss zzz}");
            if (offer.EndsAt is { } end) times.Add($"配置下架 {end:yyyy-MM-dd HH:mm:ss zzz}");
            sections.Add(ShopSection("上架时段", string.Join("\n", times)));

            var conditions = new List<string>();
            if (offer.VisibleAfter.Count > 0) conditions.Add($"通关后可见 · {string.Join("、", offer.VisibleAfter)}");
            if (offer.HiddenAfter.Count > 0) conditions.Add($"通关后隐藏 · {string.Join("、", offer.HiddenAfter)}");
            if (offer.ShopLocations.Count > 0) conditions.Add($"对应副本商店 · {string.Join("、", offer.ShopLocations)}");
            if (offer.YiPanFlag) conditions.Add("与两仪盘相关");
            sections.Add(ShopSection("兑换条件", conditions.Count == 0 ? "商品资料未列出其他条件" : string.Join("\n", conditions)));
            details.Children.Add(FormGrid(sections, columns: 3));
        }

        void AddBudget(ShopOffer offer, ShopCategory shop, long? balance, int? weeklyRemaining)
        {
            var bundles = new TextBox
            {
                Text = shopBudgets.GetValueOrDefault(offer.Id, "1"),
                MaxLength = 8,
                Width = 96,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetName(bundles, "预算份数");
            bundles.FontFamily = Resource<FontFamily>("MonoFont");
            var calculator = new StackPanel();
            var row = Columns(new GridLength(120), new GridLength(1, GridUnitType.Star));
            var input = new StackPanel();
            input.Children.Add(Text("预算份数", 12, false, "MutedBrush"));
            bundles.Margin = new Thickness(0, 6, 0, 0);
            input.Children.Add(bundles);
            Add(row, input, 0);
            var output = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var summary = MonoText("", 16, true, "TextBrush");
            var funds = MonoText("");
            funds.Margin = new Thickness(0, 5, 0, 0);
            output.Children.Add(summary);
            output.Children.Add(funds);
            Add(row, output, 1);
            calculator.Children.Add(row);
            var limit = Text("", 12, true, "ErrorBrush");
            var warning = new Border
            {
                Child = limit, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 12, 0, 0)
            };
            warning.SetResourceReference(Border.BackgroundProperty, "ErrorTintBrush");
            calculator.Children.Add(warning);
            var exchange = Button("兑换所选商品", () => { }, true);
            var availability = Text("", 12, false, "MutedBrush");
            if (!readOnlyUseBuild)
            {
                exchange.Margin = new Thickness(0, 10, 0, 5);
                calculator.Children.Add(exchange);
                calculator.Children.Add(availability);
                exchange.Click += async (_, _) =>
                {
                    if (int.TryParse(bundles.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                        await ExchangeAsync(offer, shop, inventory, n);
                };
            }
            var budgetCard = Elevated(calculator);
            budgetCard.Margin = new Thickness(0, 0, 0, 16);
            details.Children.Add(budgetCard);
            bundles.TextChanged += (_, _) => UpdateBudget();
            UpdateBudget();

            void UpdateBudget()
            {
                shopBudgets[offer.Id] = bundles.Text;
                exchange.IsEnabled = false;
                availability.Text = "";
                funds.Text = limit.Text = "";
                funds.Visibility = warning.Visibility = Visibility.Collapsed;
                if (!int.TryParse(bundles.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
                    count is < 1 or > ShopPreviewCatalog.MaxBudgetBundles)
                {
                    summary.Text = $"请输入 1 到 {ShopPreviewCatalog.MaxBudgetBundles:N0} 之间的整数份数。";
                    summary.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
                    return;
                }
                var budget = offer.Preview(count, balance);
                var blocker = offer.ExchangeBlocker(inventory, count, now);
                exchange.IsEnabled = blocker == null && CanActInventory && ReferenceEquals(CurrentInventoryView, inventory);
                availability.Text = blocker ?? "逐份核对扣款和到账，实际在售条件以游戏为准。";
                summary.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                summary.Text = $"预算 {budget.Items:N0} 件 · 合计 {budget.Cost:N0} {shop.Currency}";
                if (budget.Shortfall is decimal shortage)
                {
                    funds.SetResourceReference(TextBlock.ForegroundProperty, shortage > 0 ? "WarningBrush" : "SuccessBrush");
                    funds.Text = (shortage > 0 ? $"还缺 {shortage:N0} {shop.Currency}" : "余额足够") +
                        $" · 按余额最多负担 {budget.AffordableBundles:N0} 份";
                    funds.Visibility = Visibility.Visible;
                }
                if (weeklyRemaining is int remaining && count > remaining &&
                    (budget.ConfiguredLimit is not int configured || remaining < configured))
                {
                    limit.Text = $"预算份数超过本周剩余 {remaining:N0} 份。";
                    warning.Visibility = Visibility.Visible;
                }
                else if (budget.ConfiguredLimit is int cap && count > cap)
                {
                    limit.Text = $"预算份数超过限购上限 {cap:N0} 份。";
                    warning.Visibility = Visibility.Visible;
                }
            }
        }

        Border ShopSection(string title, string value)
        {
            var section = new StackPanel { Margin = new Thickness(0, 5, 0, 7) };
            var heading = Text(title, 13, true);
            heading.Margin = new Thickness(0, 0, 0, 8);
            section.Children.Add(heading);
            section.Children.Add(MonoText(value, 11));
            return Tile(section);
        }

        void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            offerNumber.SelectedItem=list.SelectedItem;
            ShowSelected();
        }
        void PickNumber(object sender,SelectionChangedEventArgs args)
        {
            if(offerNumber.SelectedItem is not ShopOffer selected || ReferenceEquals(list.SelectedItem,selected))return;
            list.SelectedItem=selected;
            list.ScrollIntoView(selected);
        }

        void Populate()
        {
            if (category.SelectedItem is not ShopCategory shop) return;
            shopCategoryId = shop.Id;
            shopSearch = search.Text;
            shopHideClosedConfig = hideClosed.IsChecked == true;
            shopItemFilter=(product.SelectedItem as ShopProduct)?.Id??0;
            shopAvailability=statusFilter.SelectedIndex;
            var offers=ShopPreviewCatalog.Offers.Where(o=>o.Shop==shop.Id).ToLookup(o=>o.ItemId);
            bool Include(ShopOffer offer)=>shopAvailability switch {
                1=>inventory!=null && !inventoryRefreshNeeded && offer.ExchangeBlocker(inventory,1,now)==null,
                2=>offer.WeeklyLimit!=null,
                3=>offer.RemainingThisWeek(inventory)==0,
                4=>offers[offer.ItemId].Count()>1,
                _=>true
            };
            var matches = ShopPreviewCatalog.Offers.Where(offer => offer.Shop == shop.Id &&
                (shopItemFilter==0 || offer.ItemId==shopItemFilter) && Include(offer) && offer.Matches(shopSearch.Trim()) &&
                (!shopHideClosedConfig || offer.WindowAt(now) is ShopWindowStatus.WithinWindow or ShopWindowStatus.Unspecified)).ToArray();
            if (shopAvailability==4 || shopItemFilter!=0)
                matches=matches.OrderBy(o=>o.ItemId).ThenBy(o=>(decimal)o.Price/o.Quantity).ThenBy(o=>o.Id).ToArray();
            var selected = matches.FirstOrDefault(offer => offer.Id == selectedShopOffer) ?? matches.FirstOrDefault();
            list.SelectionChanged -= OnSelectionChanged;
            offerNumber.SelectionChanged-=PickNumber;
            offerNumber.ItemsSource=matches;
            offerNumber.SelectedItem=selected;
            offerNumber.IsEnabled=matches.Length>0;
            offerNumber.SelectionChanged+=PickNumber;
            list.ItemsSource = matches;
            list.SelectedItem = selected;
            if (selected is not null) list.ScrollIntoView(selected);
            list.SelectionChanged += OnSelectionChanged;
            count.Text = $"{matches.Length:N0} 项";
            ShowSelected();
        }

        category.SelectionChanged += (_, _) => { shopItemFilter=0;Products();Populate(); };
        product.SelectionChanged+=(_,_)=>{if(!updatingProducts) Populate();};
        statusFilter.SelectionChanged+=(_,_)=>Populate();
        search.TextChanged += (_, _) => Populate();
        hideClosed.Checked += (_, _) => Populate();
        hideClosed.Unchecked += (_, _) => Populate();
        Populate();
        return panel;
    }
}
