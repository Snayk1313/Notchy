using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Notchy;

public partial class App : Application
{
    internal const string SingleInstanceName = "Notchy.SingleInstance";

    /// <summary>Running the snapshot tests (test builds): what they change stays in memory, never on disk (the user's own Notchy may be open).</summary>
    public static bool IsSnapshot { get; private set; }
    private Mutex? _mutex;
    private static System.Windows.Forms.NotifyIcon? _tray;
    private static SettingsWindow? _settingsWindow, _setupWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
#if DEBUG
        int netTest = Array.IndexOf(e.Args, "--netdiag");
        if (netTest >= 0 && netTest + 1 < e.Args.Length)
        {
            base.OnStartup(e);
            Dispatcher.InvokeAsync(async () =>
            {
                await FastHttp.DiagnoseAsync(e.Args[netTest + 1]);
                Shutdown();
            });
            return;
        }

        int geminiTest = Array.IndexOf(e.Args, "--geminidiag");
        if (geminiTest >= 0 && geminiTest + 1 < e.Args.Length)
        {
            base.OnStartup(e);
            Dispatcher.InvokeAsync(async () =>
            {
                await GeminiRunner.DiagnoseAsync(e.Args[geminiTest + 1]);
                Shutdown();
            });
            return;
        }

        int iconTest = Array.IndexOf(e.Args, "--icontest");
        if (iconTest >= 0 && iconTest + 3 < e.Args.Length)
        {
            base.OnStartup(e);
            DesktopAppIcon.SaveTest(e.Args[iconTest + 1], e.Args[iconTest + 2], e.Args[iconTest + 3]);
            Shutdown();
            return;
        }

        int spd = Array.IndexOf(e.Args, "--spdiag");
        if (spd >= 0 && spd + 1 < e.Args.Length)
        {
            base.OnStartup(e);
            string outFile = e.Args[spd + 1];
            Dispatcher.InvokeAsync(async () =>
            {
                var sp = new SpotifyService();
                string r = await sp.DiagnoseAsync() + Environment.NewLine +
                           (Array.IndexOf(e.Args, "--like") >= 0 ? await sp.LikeRoundTripAsync() : "");
                System.IO.File.WriteAllText(outFile, r);
                Shutdown();
            });
            return;
        }

        int selTest = Array.IndexOf(e.Args, "--seltest");
        if (selTest >= 0 && selTest + 1 < e.Args.Length)
        {
            // debug: read the selection of the current foreground window both ways
            base.OnStartup(e);
            string outFile = e.Args[selTest + 1];
            Dispatcher.InvokeAsync(async () =>
            {
                var fg = ScreenContext.ForegroundWindow();
                var a = await ScreenContext.FocusedSelectionAsync(fg);
                var b = await ScreenContext.SelectionViaCopyAsync(fg);
                System.IO.File.WriteAllText(outFile, $"app={ScreenContext.AppName(fg)}" + Environment.NewLine +
                    $"uia={a?.Text} sel={a?.FromSelection}" + Environment.NewLine + $"copy={b?.Text} sel={b?.FromSelection}");
                Shutdown();
            });
            return;
        }

        int diag = Array.IndexOf(e.Args, "--diag");
        if (diag >= 0 && diag + 3 < e.Args.Length)
        {
            // debug: read the text at a screen point and the playing app's volume, write them to a file
            base.OnStartup(e);
            int dx = int.Parse(e.Args[diag + 1]), dy = int.Parse(e.Args[diag + 2]);
            string outFile = e.Args[diag + 3];
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var t = await ScreenContext.TextAtAsync(dx, dy);
                AudioService audio = null!;
                bool ok = false; float v = 0; bool m = false;
                Dispatcher.Invoke(() =>
                {
                    audio = new AudioService(); // same thread as the real app (UI / STA)
                    ok = audio.TryGetApp("Spotify", out v, out m);
                });
                System.IO.File.WriteAllText(outFile,
                    $"text[{t?.App}|sel={t?.FromSelection}]: {t?.Text}" + Environment.NewLine +
                    $"spotifySession={ok} volume={v:0.00} muted={m}" + Environment.NewLine);
                Dispatcher.Invoke(Shutdown);
            });
            return;
        }

#if DEBUG
        int diagBlock = Array.IndexOf(e.Args, "--diagblock");
        if (diagBlock >= 0 && diagBlock + 4 < e.Args.Length)
        {
            // debug: the block of text at a screen point of the page in window "<title>…", even under other windows
            base.OnStartup(e);
            string title = e.Args[diagBlock + 1], outFile = e.Args[diagBlock + 4];
            var pt = new System.Windows.Point(int.Parse(e.Args[diagBlock + 2]), int.Parse(e.Args[diagBlock + 3]));
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                string result;
                try
                {
                    // "proc:Name" = that app's main window, whatever its title
                    var win = System.Linq.Enumerable.First(System.Diagnostics.Process.GetProcesses(), p => p.MainWindowHandle != IntPtr.Zero &&
                        (title.StartsWith("proc:") ? p.ProcessName == title[5..] : p.MainWindowTitle.StartsWith(title))).MainWindowHandle;
                    var doc = System.Windows.Automation.AutomationElement.FromHandle(win).FindFirst(System.Windows.Automation.TreeScope.Descendants,
                        new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Document));
                    ScreenContext.BlockTrace = new System.Text.StringBuilder();
                    // (the window may be covered, so no "element at this point": the visible text piece holding it)
                    var under = System.Linq.Enumerable.FirstOrDefault(System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Where(
                        System.Linq.Enumerable.Cast<System.Windows.Automation.AutomationElement>(doc.FindAll(System.Windows.Automation.TreeScope.Descendants,
                        new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty, System.Windows.Automation.ControlType.Text))),
                        t => t.Current.BoundingRectangle.Contains(pt)), t => t.Current.BoundingRectangle.Width * t.Current.BoundingRectangle.Height));
                    ScreenContext.BlockTrace.AppendLine("under=" + (under == null ? "none" : $"'{under.Current.Name[..Math.Min(20, under.Current.Name.Length)]}' {under.Current.BoundingRectangle}"));
                    var (text, lines) = ScreenContext.BlockAt((System.Windows.Automation.TextPattern)doc.GetCurrentPattern(System.Windows.Automation.TextPattern.Pattern), pt, under);
                    result = text + "\r\nlines=" + string.Join(" ; ", lines);
                    // the highlighter for these lines, as an image + where it goes on screen (the window itself skips prints)
                    result += Dispatcher.Invoke(() =>
                    {
                        if (lines.Length == 0) return "";
                        var marker = new TextMarker();
                        marker.Mark(lines, 0);
                        marker.UpdateLayout();
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(marker.Width), (int)Math.Ceiling(marker.Height), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render((System.Windows.Media.Visual)marker.Content);
                        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var f = File.Create(outFile + ".png")) png.Save(f);
                        string at = $"\r\nmarker={marker.Left:0},{marker.Top:0}";
                        marker.Close();
                        return at;
                    });
                }
                catch (Exception ex) { result = "ERROR " + ex.Message; }
                System.IO.File.WriteAllText(outFile, result + "\r\n---\r\n" + ScreenContext.BlockTrace);
                Dispatcher.Invoke(Shutdown);
            });
            return;
        }
#endif

        int lens = Array.IndexOf(e.Args, "--lens");
        if (lens >= 0 && lens + 1 < e.Args.Length)
        {
            // debug: open only the "draw to search" overlay and write the result path to <dir>\lens-result.txt
            base.OnStartup(e);
            string dir = e.Args[lens + 1];
            _ = LensWindow.SelectAsync(dir).ContinueWith(t =>
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "lens-result.txt"), t.Result ?? "(cancelled)");
                Dispatcher.Invoke(Shutdown);
            });
            return;
        }

#endif
#if DEBUG
        int snap = Array.IndexOf(e.Args, "--snapshot");
        bool snapshot = snap >= 0 && snap + 1 < e.Args.Length;
        IsSnapshot = snapshot;

        if (!snapshot)
#endif
        {
            _mutex = new Mutex(true, SingleInstanceName, out bool created);
            if (!created)
            {
                Shutdown();
                return;
            }
            if (Array.IndexOf(e.Args, InstallCard.AfterUpdateArg) >= 0) Thread.Sleep(InstallCard.AfterUpdateWaitMs);
            InstallCard.CleanLeftovers();
        }

        Native.DisablePowerThrottling();
        base.OnStartup(e);
        Loc.Language = AppSettings.Current.Language;

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log(args.ExceptionObject as Exception);

        // Soft click on every button / toggle in the app.
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is ToggleButton) SoundService.Play(Sfx.Toggle);
                else if (s is Button b && b.Tag as string != "nosound") SoundService.Play(Sfx.Click);
            }));

        SoundService.Warmup();

#if DEBUG
        if (Environment.GetEnvironmentVariable("NOTCHY_GEMINI_UI") == "1") AppSettings.Current.ChatUseGemini = true;
        if (snapshot)
        {
            // preview overrides (not saved): NOTCHY_GLOW=0..3, NOTCHY_GRADIENT=0..100
            if (int.TryParse(Environment.GetEnvironmentVariable("NOTCHY_GLOW"), out int glow)) AppSettings.Current.GlowLevel = glow;
            if (int.TryParse(Environment.GetEnvironmentVariable("NOTCHY_GRADIENT"), out int grad)) AppSettings.Current.GradientStrength = grad;
            if (Environment.GetEnvironmentVariable("NOTCHY_GEMINI_TESTKEY") != null) AppSettings.Current.ChatUseGemini = true;
        }

#endif
        var window = new MainWindow();
        MainWindow = window;
        window.Show();

#if DEBUG
        if (snapshot)
        {
            string folder = e.Args[snap + 1];
            // a test that breaks halfway writes why and closes (left open, it would stay on the screen next to the real one)
            window.SnapshotAsync(folder).ContinueWith(t =>
            {
                if (t.Exception is not { } failed) return;
                try { System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "erro.txt"), failed.ToString()); } catch { }
                Shutdown(1);
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        int rt = Array.IndexOf(e.Args, "--replacetest");
        if (rt >= 0 && rt + 1 < e.Args.Length)
        {
            _ = window.ReplaceSelfTestAsync(e.Args[rt + 1]);
            return;
        }
        int citytest = Array.IndexOf(e.Args, "--citytest");
        if (citytest >= 0 && citytest + 1 < e.Args.Length)
        {
            Dispatcher.InvokeAsync(async () =>
            {
                await System.Threading.Tasks.Task.Delay(1500);
                OpenSetup();
                await _setupWindow!.CitySearchTestAsync(e.Args[citytest + 1]);
                _setupWindow!.Close();
            });
        }
        int setupShots = Array.IndexOf(e.Args, "--setupshots");
        if (setupShots >= 0 && setupShots + 1 < e.Args.Length)
        {
            Dispatcher.InvokeAsync(async () =>
            {
                await System.Threading.Tasks.Task.Delay(1500);
                OpenSetup();
                await _setupWindow!.SetupShotsAsync(e.Args[setupShots + 1]);
            });
        }
        if (Array.IndexOf(e.Args, "--setupwalk") >= 0)
        {
            Dispatcher.InvokeAsync(async () =>
            {
                await System.Threading.Tasks.Task.Delay(1500);
                OpenSetup();
                await _setupWindow!.SetupWalkAsync();
            });
        }
        int cal = Array.IndexOf(e.Args, "--caltest");
        if (cal >= 0 && cal + 1 < e.Args.Length)
        {
            _ = window.CalendarTestAsync(e.Args[cal + 1]);
            return;
        }
        int eye = Array.IndexOf(e.Args, "--eyetest");
        if (eye >= 0 && eye + 1 < e.Args.Length)
        {
            OpenSettings("look");
            _ = _settingsWindow!.EyeTestAsync(e.Args[eye + 1]);
            return;
        }
        int upd = Array.IndexOf(e.Args, "--updtest");
        if (upd >= 0 && upd + 1 < e.Args.Length)
        {
            OpenSettings("about");
            _ = _settingsWindow!.UpdateTestAsync(e.Args[upd + 1]);
            return;
        }

#endif
        _tray = CreateTray();
        AppSettings.Changed += () => Loc.Language = AppSettings.Current.Language;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        (this.MainWindow as Notchy.MainWindow)?.LeaveNote(); // a note typed just before quitting isn't lost
        NotesWindow.Current?.SaveForExit();
        OsdHider.Restore(); // Windows gets its volume pop-up back
        QuietMode.OnAppExit(); // ...and its notifications
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        base.OnExit(e);
    }

    public static void OpenSettings(string? page = null)
    {
        if (_settingsWindow == null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow();
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (page != null) _settingsWindow.ShowPage(page);
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    /// <summary>The assistant of the first opening (it can also be opened again from the settings).</summary>
    public static void OpenSetup()
    {
        if (_setupWindow == null || !_setupWindow.IsLoaded)
        {
            _setupWindow = new SettingsWindow(setup: true);
            _setupWindow.Closed += (_, _) => _setupWindow = null;
            _setupWindow.Show();
        }
        // Windows opens it behind the app in use when Notchy isn't in front: this brings it up once, without keeping it on top
        _setupWindow.Topmost = true;
        _setupWindow.Activate();
        _setupWindow.Topmost = false;
    }

    public static void Notify(string title, string text)
    {
        if (SoundService.Hushed) return; // "Não perturbe" while focusing
        try
        {
            _tray?.ShowBalloonTip(4000, title, string.IsNullOrWhiteSpace(text) ? " " : text, System.Windows.Forms.ToolTipIcon.None);
        }
        catch
        {
            // ignore
        }
    }

    private System.Windows.Forms.NotifyIcon CreateTray()
    {
        var tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = TrayIconFactory.Create(),
            Text = "Notchy",
            Visible = true
        };
        // right click: Notchy's own menu (dark, rounded, with a real switch) instead of Windows' menu
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Right) TrayMenu.ShowAtCursor();
        };
        tray.DoubleClick += (_, _) => OpenSettings();
        return tray;
    }

    internal static void Log(Exception? ex)
    {
        if (ex == null || ex is System.Threading.Tasks.TaskCanceledException { InnerException: TimeoutException }) return; // a slow server, not a bug
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            string file = Path.Combine(AppSettings.Folder, "error.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Move(file, Path.ChangeExtension(file, ".old.log"), overwrite: true);
            File.AppendAllText(file,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch
        {
            // ignore logging failures
        }
    }
}

internal static class TrayIconFactory
{
    public static System.Drawing.Icon Create(int size = 32)
    {
        using var bmp = new System.Drawing.Bitmap(size, size);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);
            g.ScaleTransform(size / 32f, size / 32f);
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            var r = new System.Drawing.RectangleF(1, 8, 30, 16);
            float d = 16;
            path.AddArc(r.X, r.Y, d, d, 90, 180);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 180);
            path.CloseFigure();
            using var white = new System.Drawing.SolidBrush(System.Drawing.Color.White);
            using var black = new System.Drawing.SolidBrush(System.Drawing.Color.Black);
            g.FillPath(white, path);
            g.FillEllipse(black, 11, 12, 4, 8);
            g.FillEllipse(black, 17, 12, 4, 8);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>The same icon as a WPF image (for window / taskbar icons).</summary>
    public static System.Windows.Media.ImageSource CreateImage(int size = 64)
    {
        using var icon = Create(size);
        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }
}
