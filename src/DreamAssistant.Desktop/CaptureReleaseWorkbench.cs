using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private AppDialog CaptureReleaseDialog(CaptureRelease release,List<CaptureMiss> selected,string saveId,bool mount)
    {
        var dialog=new AppDialog(this,"核对未达标放生名单",660);
        dialog.Body.Children.Add(AppDialog.Label($"{SaveCaption(saveId)} · {(mount?"坐骑":"宠物")} · 以下为新读取的未达标个体。请对照游戏逐只核实来源。放生不可撤销。"));
        var choices=new List<(CheckBox Box,CaptureMiss Miss)>();
        var phrase=AppDialog.Label("");
        var input=new TextBox {MaxLength=24};
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var start=dialog.AddAction("逐只放生并核对",DialogChoice.Primary);
        void Update()
        {
            selected.Clear();
            selected.AddRange(choices.Where(pair=>pair.Box.IsChecked==true).Select(pair=>pair.Miss));
            string required=$"放生{selected.Count}只";
            phrase.Text=selected.Count==0?"请勾选确实要放生的个体。":$"已选择 {selected.Count} 只，输入「{required}」确认本次名单。每只处理后重新读取背包。";
            start.IsEnabled=selected.Count>0 && input.Text==required;
        }
        foreach(var miss in release.Candidates)
        {
            var unit=miss.Row;
            var box=new CheckBox {Content=$"序号 {miss.Slot} · {unit.Name}（{unit.SpeciesName}） · Lv.{unit.Level}",IsChecked=false};
            choices.Add((box,miss));
            box.Checked+=(_,_)=>{input.Clear();Update();};
            box.Unchecked+=(_,_)=>{input.Clear();Update();};
            var body=new StackPanel();
            body.Children.Add(box);
            body.Children.Add(AppDialog.Label($"生命 {unit.HealthAptitude} · 攻击 {unit.AttackAptitude} · 防御 {unit.DefenseAptitude}"+
                (mount?"":$" · 潜力 {unit.Potential} · 根骨 {unit.Bone} · 灵力 {unit.Spirit} · {(unit.IsBaby==true?"宝宝":"普通")}")));
            body.Children.Add(Text(miss.Reason,13,true,"ErrorBrush"));
            dialog.Body.Children.Add(Card(body));
        }
        dialog.Body.Children.Add(phrase);
        dialog.Body.Children.Add(input);
        input.TextChanged+=(_,_)=>Update();
        Update();
        return dialog;
    }

    private (string Message,GameInventoryReadback? Verified) RunCaptureRelease(CaptureRelease plan,List<CaptureMiss> selected,GameAccountIdentity account,GameResourceContext context)
    {
        var dialog=new AppDialog(this,"正在核对放生结果");
        var message=AppDialog.Label("每次仅提交一只，正在核对背包。");
        dialog.Body.Children.Add(message);
        bool stop=false,done=false,started=false;
        GameInventoryReadback? verified=null;
        int completed=0;
        string outcome="结果未确认，请刷新背包核对。";
        void Stop(){stop=true;message.Text="已请求停止，正在等待本次回读。";}
        dialog.Actions.Children.Add(Button("本只结束后停止",Stop));
        dialog.Closing+=(_,e)=>{if(!done){e.Cancel=true;Stop();}};
        dialog.ContentRendered+=async (_,_)=>{
            if(started)return;
            started=true;
            bool Changed()=>accountUiClosed || AccountState.ResourceContext!=context;
            try
            {
                var report=await plan.ExecuteAsync(selected,async key=>{
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    return await accountAdapter.ApplyInventoryActionAsync(account,context.Save,key,timeout.Token);
                },()=>stop || Changed(),count=>{
                    completed=count;
                    message.Text=$"已核对 {completed}/{selected.Count} 只。";
                });
                outcome=report.Message;
                if(!Changed())
                {
                    if(!stop && report.Count==selected.Count)verified=report.Latest;
                    inventoryReadback=report.Latest;
                    inventoryRefreshNeeded=report.Latest==null;
                }
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or
                GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
            {
                if(!Changed()){inventoryReadback=null;inventoryRefreshNeeded=true;}
            }
            finally {done=true;dialog.Close();}
        };
        readingResources=inventoryOperationPending=true;
        inventoryError=inventoryMessage=null;
        RefreshMaterialIndicators();
        try{dialog.ShowDialog();}
        finally
        {
            readingResources=inventoryOperationPending=false;
            if(!accountUiClosed){RefreshAccountIndicators();WriteConnectionDiagnostic();}
        }
        return ($"已核实放生 {completed}/{selected.Count} 只。"+outcome,verified);
    }
}
