using System.Windows;

namespace DreamAssistant.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            AppDialog.ShowMessage(MainWindow, "操作未完成", args.Exception.Message);
            args.Handled = true;
        };
        try
        {
            if(e.Args is ["--apply-update"]){Shutdown(UpdateInstaller.Install());return;}
            var window = new MainWindow(e.Args);
            MainWindow = window;
            window.ContentRendered+=(_,_)=>UpdateInstaller.Signal(e.Args);
            window.Show();
        }
        catch (Exception ex)
        {
            AppDialog.ShowMessage(null, "无法启动造梦行囊", ex.Message);
            Shutdown(1);
        }
    }
}
