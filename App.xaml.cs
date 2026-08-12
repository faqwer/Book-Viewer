using System;
using System.Windows;

namespace Book_Viewer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var mainWindow = new MainWindow();

            MainWindow = mainWindow;

            // Closing은 정상 종료를 커버한다.
            // 로그오프·시스템 종료까지 방어하기 위한 보강.
            SessionEnding += (_, _) =>
                mainWindow.FlushPendingSaves();

            mainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.ToString(),
                "BOOK VIEWER 시작 오류",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(-1);
        }
    }
}