using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private readonly Queue<(DateTime Time,string Message,bool Warning)> executionOutput=[];
    private Window? outputWindow;
    private Action? redrawOutput;
    private bool outputRefreshQueued;
    private const int OutputLimit=2000;

    private void AppendOutput(string message,bool warning)
    {
        executionOutput.Enqueue((DateTime.Now,message,warning));
        if(executionOutput.Count>OutputLimit)executionOutput.Dequeue();
        if(redrawOutput==null || outputRefreshQueued)return;
        outputRefreshQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            outputRefreshQueued=false;
            redrawOutput?.Invoke();
        }));
    }

    private void ShowExecutionOutput()
    {
        if(outputWindow!=null)
        {
            if(outputWindow.WindowState==WindowState.Minimized)outputWindow.WindowState=WindowState.Normal;
            outputWindow.Activate();return;
        }
        var view=BuildOutputPanel(out var refresh);
        var window=new Window
        {
            Owner=this,ShowActivated=captureDirectory==null,Title="造梦行囊 · 运行输出",Width=Math.Min(830,SystemParameters.WorkArea.Width),
            Height=Math.Min(590,SystemParameters.WorkArea.Height),MinWidth=520,MinHeight=320,Content=view,
            Icon=new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")),
            UseLayoutRounding=true,SnapsToDevicePixels=true,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily
        };
        window.SetResourceReference(BackgroundProperty,"CanvasBrush");
        window.SetResourceReference(ForegroundProperty,"TextBrush");
        outputWindow=window;redrawOutput=refresh;
        window.PreviewKeyDown+=(_,e)=>{
            if(e.Key==System.Windows.Input.Key.Escape) { e.Handled=true;window.Close(); }
        };
        window.Closed+=(_,_)=>{outputWindow=null;redrawOutput=null;};
        window.Show();
        refresh();
    }

    private FrameworkElement BuildOutputPanel(out Action refresh)
    {
        var layout = new DockPanel();
        var bar=new DockPanel { Margin=new(0,0,0,12) };
        var title=Text("运行输出",17,true);
        title.VerticalAlignment=VerticalAlignment.Center;
        title.Margin=new(0,0,16,0);
        bar.Children.Add(title);
        var warnings=new CheckBox {Content="只看异常",VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)};
        var follow=new CheckBox {Content="跟随最新",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)};
        DockPanel.SetDock(follow,Dock.Right);bar.Children.Add(follow);
        DockPanel.SetDock(warnings,Dock.Right);bar.Children.Add(warnings);
        var search=new TextBox { Tag="搜索任务、奖励或停止原因",MaxLength=96 };
        AutomationProperties.SetName(search,"搜索运行输出");
        bar.Children.Add(search);
        DockPanel.SetDock(bar,Dock.Top);layout.Children.Add(bar);
        var footer=new DockPanel { Margin=new(0,10,0,0) };
        var close=Button("关闭输出",()=>Window.GetWindow(layout)?.Close());
        close.ToolTip="Esc 关闭输出窗口，执行中的任务继续运行";
        close.Margin=new(10,0,0,0);
        DockPanel.SetDock(close,Dock.Right);footer.Children.Add(close);
        var count=HelpText("");count.VerticalAlignment=VerticalAlignment.Center;
        footer.Children.Add(count);
        DockPanel.SetDock(footer,Dock.Bottom);layout.Children.Add(footer);
        var log=new TextBox
        {
            IsReadOnly=true,IsUndoEnabled=false,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            VerticalContentAlignment=VerticalAlignment.Top,Padding=new(12),MinHeight=100,
            FontFamily=Resource<FontFamily>("MonoFont"),FontSize=12.5,
            Background=Brushes.Transparent,BorderBrush=Brushes.Transparent
        };
        AutomationProperties.SetName(log,"运行输出内容");
        var viewport = Callout(log, "CardBrush");
        viewport.Padding = new(0);
        viewport.CornerRadius = new(8);
        layout.Children.Add(viewport);
        void Draw()
        {
            var visible=executionOutput.Where(e=>(warnings.IsChecked!=true || e.Warning) &&
                e.Message.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
            int start=log.SelectionStart,length=log.SelectionLength;
            double offset=log.VerticalOffset;
            string content=string.Join("\r\n\r\n",visible.Select(e=>$"{e.Time:HH:mm:ss}  "+(e.Warning?"[异常]  ":"")+e.Message));
            if(log.Text!=content)log.Text=content;
            if(follow.IsChecked==true)log.ScrollToEnd();
            else
            {
                if(length>0 && start+length<=log.Text.Length)log.Select(start,length);
                log.ScrollToVerticalOffset(offset);
            }
            count.Text=$"显示 {visible.Length:N0} / {executionOutput.Count:N0} 条   ·   本次运行保留最近 {OutputLimit:N0} 条，选中文字可按 Ctrl+C 复制";
        }
        search.TextChanged+=(_,_)=>Draw();
        warnings.Checked+=(_,_)=>Draw();warnings.Unchecked+=(_,_)=>Draw();
        follow.Checked+=(_,_)=>Draw();
        refresh=Draw;Draw();
        var frame = Callout(layout, "CanvasBrush", "TopHighlightBrush");
        frame.Padding = new(18, 16, 18, 16);
        frame.CornerRadius = new(0);
        return frame;
    }
}
