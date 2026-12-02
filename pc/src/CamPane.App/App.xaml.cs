// アプリの入口: 多重起動を防ぎ(2 つ目は先の方の窓を前に出して終わる)、部品(AppHost)・トレイ・メインの窓を作る。--tray(自動起動)ならトレイだけで始める(起動画面も出さない)。
// 最初の StreamConfig で映像の窓を開き(D-6)、切り替えでは同じ窓に付け直す。切断で閉じる(keepWindowOnDisconnect なら残す)。窓を開くのはここだけ。
// 入口が App でないとき(Smoke)は何も作らない。終わる時に Bye(shutdown)・reverse --remove を済ませる。1 秒ごとに AppHost.Sample を呼ぶ。
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using CamPane.Core;
using CamPane.Platform;

namespace CamPane.App;

public partial class App : Application
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SingleInstance? _single;
    private AppHost? _host;
    private Tray? _tray;
    private MainWindow? _main;
    private VideoWindow? _video;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Assembly.GetEntryAssembly() != typeof(App).Assembly)
        {
            // 確かめの exe(Smoke)が new App() した後に Dispatcher を回すと、ここが呼ばれる。本物の部品・トレイ・窓を作らない
            return;
        }

        _single = SingleInstance.TryAcquire(SingleInstance.DefaultName, () => Dispatcher.BeginInvoke(ShowMain));
        if (_single is null)
        {
            Shutdown(); // 先に動いている方へ合図を送った
            return;
        }

        // 起動画面: 普通に開いたときだけ(自動起動の --tray では出さない)。メインの窓が描き終えたら消す(TabSpan v0.4.0 と同じ)
        SplashScreen? splash = null;
        if (ShowsSplash(e.Args))
        {
            splash = new SplashScreen(typeof(App).Assembly, SplashResource);
            splash.Show(autoClose: false, topMost: false);
        }

        var host = _host = new AppHost();
        Strings.UseLanguage(host.Settings.Language); // 窓を作る前に 1 回だけ(次の起動から変わる)
        _main = new MainWindow(host);
        MainWindow = _main;
        _main.StopShowingRequested += StopShowing;
        var tray = _tray = new Tray(ShowMain, StopShowing, ExitFromTray);
        host.Changed += () => Dispatcher.BeginInvoke(() => tray.Refresh(host));
        host.ConfigReceived += (receiver, config, name) => Dispatcher.BeginInvoke(() => OpenVideo(host, receiver, config, name));
        host.DecodeFailed += () => Dispatcher.BeginInvoke(() => _video?.ShowCannotDisplay());
        host.SessionEnded += () => Dispatcher.BeginInvoke(OnSessionEnded);
        tray.Refresh(host);
        tray.Show();
        _timer.Tick += (_, _) => host.Sample();
        _timer.Start();
        if (splash is not null)
        {
            _main.ContentRendered += (_, _) => splash.Close(TimeSpan.FromMilliseconds(250));
            _main.ShowAndActivate();
        }
    }

    /// <summary>起動画面の絵(Resource)。</summary>
    internal const string SplashResource = "Assets/splash-card.png";

    /// <summary>起動画面を出すか。--tray(Windows の起動時の自動起動)ではトレイだけで始めるので出さない。窓を出すかどうかも同じ判定。</summary>
    internal static bool ShowsSplash(IEnumerable<string> args) => !args.Contains(StartupRegistration.TrayArgument);

    private void ShowMain() => _main?.ShowAndActivate();

    /// <summary>D-6: 最初の StreamConfig で映像の窓を開く。開いていれば付け直す(カメラの切り替え・つなぎ直し)。</summary>
    private void OpenVideo(AppHost host, StreamReceiver receiver, StreamConfigMsg config, string deviceName)
    {
        if (_video is { } open)
        {
            open.Attach(receiver, config, deviceName);
            return;
        }

        var video = _video = new VideoWindow(host, receiver, config, deviceName);
        video.Closed += (_, _) =>
        {
            if (ReferenceEquals(_video, video))
            {
                _video = null;
            }
        };
        video.Show();
    }

    /// <summary>FR-5: 切断したら窓を閉じる。設定で「閉じずに最後の絵を残す」なら残す。</summary>
    private void OnSessionEnded()
    {
        if (_video is not { } video)
        {
            return;
        }

        if (_host?.Settings.KeepWindowOnDisconnect == true)
        {
            video.Detach();
        }
        else
        {
            video.CloseByHost();
        }
    }

    /// <summary>トレイ・メインの「映像を止める」: 映像の窓を閉じる(閉じると Notice(stop))。窓が無ければ Notice(stop) だけ。</summary>
    private void StopShowing()
    {
        if (_video is { } video)
        {
            video.Close();
        }
        else
        {
            _ = _host?.StopShowingAsync();
        }
    }

    private void ExitFromTray()
    {
        _video?.CloseByHost(); // 終了の Bye(shutdown) で端末は止まる
        if (_main is not null)
        {
            _main.AllowClose = true;
            _main.Close();
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _timer.Stop();
        _tray?.Dispose();
        // 端末へ Bye を送り、reverse を外すまで待つ(長くても数秒)
        _host?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(20));
        _single?.Dispose();
        base.OnExit(e);
    }
}
