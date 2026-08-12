using System;
using System.Windows;

namespace Book_Viewer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 시작 이후에 터진 예외는 지금까지 아무 안내 없이
        // 프로세스를 죽였다. 읽던 위치를 잃지 않도록 붙잡아 두고
        // 무슨 일인지 보여 준다.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                args.Exception.ToString(),
                "BOOK VIEWER 오류",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            args.Handled = true;
        };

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