using System.Diagnostics;
using System.Globalization;
using ZWallpaper.Desktop;
using ZWallpaper.Mpv;

namespace ZWallpaper.Poc;

internal static class Program
{
    private static readonly object LogGate = new();

    private static int Main(string[] args)
    {
        if (!PocOptions.TryParse(args, out var opt, out var error))
        {
            if (error is not null)
                Console.Error.WriteLine($"Error: {error}\n");
            PocOptions.PrintUsage();
            return 1;
        }

        Console.WriteLine("ZWallpaper - Phase 0 proof of concept\n");

        // 1. Screens -----------------------------------------------------------------
        var monitors = MonitorManager.GetMonitors();
        Console.WriteLine("Monitors:");
        foreach (var m in monitors)
            Console.WriteLine($"  {m}");
        Console.WriteLine($"  Virtual screen: {MonitorManager.GetVirtualScreen()}\n");
        if (opt.ListMonitorsOnly)
            return 0;

        if (opt.FullscreenCheck)
        {
            var found = FullscreenDetector.Find(monitors.Select(m => m.Bounds).ToArray(), includeMaximized: true);
            foreach (var m in monitors)
            {
                var cover = found.FirstOrDefault(w => w.Covers(m.Bounds));
                Console.WriteLine(cover is null
                    ? $"  #{m.Index}: nothing fullscreen"
                    : $"  #{m.Index}: {cover.Describe()} ({cover.ClassName}, {DesktopDiagnostics.Hex(cover.Handle)}, {cover.Bounds})");
            }
            return 0;
        }

        // 2. Desktop layers ------------------------------------------------------------
        DesktopHost host;
        try
        {
            host = DesktopHost.Locate(Log);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not find the wallpaper layer: {ex.Message}\n");
            Console.WriteLine(DesktopDiagnostics.DumpTree());
            return 2;
        }

        Console.WriteLine(host.Describe() + "\n");
        if (opt.Diag)
            Console.WriteLine(DesktopDiagnostics.DumpTree());
        if (opt.VideoPath is null)
            return 0;

        ScreenRect target;
        if (opt.Span)
            target = MonitorManager.GetVirtualScreen();
        else if (opt.MonitorIndex >= 0 && opt.MonitorIndex < monitors.Count)
            target = monitors[opt.MonitorIndex].Bounds;
        else
        {
            Console.Error.WriteLine($"Monitor #{opt.MonitorIndex} does not exist (see --monitors).");
            return 1;
        }

        // 3. Wallpaper window + mpv -------------------------------------------------------
        var window = WallpaperWindow.Create(target);
        MpvPlayer? player = null;
        Task? shutdown = null;
        int quitting = 0;

        try
        {
            window.Destroyed += (_, _) =>
            {
                if (Volatile.Read(ref quitting) == 0)
                    Log("Wallpaper window was destroyed from outside (explorer restarted?). Exiting.");
                MessageLoop.Quit();
            };

            host.Attach(window.Handle, target, opt.Attach, opt.Layered);
            if (opt.Diag)
                Console.WriteLine(DesktopDiagnostics.DumpTree(window.Handle));

            try
            {
                player = new MpvPlayer(window.Handle, BuildMpvOptions(opt), Log, opt.LogLevel);
            }
            catch (DllNotFoundException)
            {
                Console.Error.WriteLine("libmpv-2.dll not found. Put it in lib/libmpv/ and rebuild (see lib/libmpv/README.md).");
                return 3;
            }

            Log($"libmpv client API {MpvPlayer.ClientApiVersion}, loading {opt.VideoPath}");
            player.Load(opt.VideoPath);

            void RequestQuit()
            {
                if (Interlocked.Exchange(ref quitting, 1) == 1)
                    return;
                Log("Stopping…");
                // Shut mpv down off the UI thread: its video window is a child of ours, so this
                // thread must keep pumping messages while mpv tears it down.
                var p = player!;
                shutdown = Task.Run(() =>
                {
                    p.Dispose();
                    window.Close();
                });
            }

            Console.CancelKeyPress += (_, e) => { e.Cancel = true; RequestQuit(); };
            StartKeyboardThread(player, RequestQuit, () => Volatile.Read(ref quitting) == 1);

            using var autoQuit = opt.DurationSeconds is { } secs
                ? new Timer(_ =>
                {
                    Log($"Info: {player.Describe()}");
                    if (opt.Diag)
                        Console.WriteLine(DesktopDiagnostics.DumpTree(window.Handle));
                    RequestQuit();
                }, null, TimeSpan.FromSeconds(secs), Timeout.InfiniteTimeSpan)
                : null;

            Console.WriteLine("\nRunning. Keys: P pause/resume   M mute   I info   Q quit\n");

            // 4. Pump messages until the window is gone ------------------------------------
            MessageLoop.Run();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex}");
            return 4;
        }
        finally
        {
            shutdown?.Wait();
            player?.Dispose();   // no-op if already disposed
            window.Dispose();    // no-op if already destroyed
            DesktopHost.RefreshWallpaper();
            Log("Desktop restored.");
        }
    }

    private static Dictionary<string, string> BuildMpvOptions(PocOptions opt)
    {
        var o = new Dictionary<string, string>();
        switch (opt.Fit)
        {
            case "fill": o["panscan"] = "1.0"; break;    // crop to cover the screen
            case "fit": o["panscan"] = "0.0"; break;     // letterbox
            case "stretch": o["keepaspect"] = "no"; break;
        }

        if (opt.Audio)
        {
            o["mute"] = "no";
            o["volume"] = opt.Volume.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            o["aid"] = "no"; // don't even decode audio
        }

        if (opt.NoFlip)
            o["d3d11-flip"] = "no";
        foreach (var (name, value) in opt.MpvOptions)
            o[name] = value;
        return o;
    }

    private static void StartKeyboardThread(MpvPlayer player, Action requestQuit, Func<bool> isQuitting)
    {
        if (Console.IsInputRedirected)
            return;

        var process = Process.GetCurrentProcess();
        var lastCpu = process.TotalProcessorTime;
        var lastWall = Stopwatch.StartNew();

        var thread = new Thread(() =>
        {
            while (!isQuitting())
            {
                var key = Console.ReadKey(intercept: true);
                try
                {
                    switch (char.ToLowerInvariant(key.KeyChar))
                    {
                        case 'p':
                            player.Command("cycle", "pause");
                            Log(player.GetProperty("pause") == "yes" ? "Paused" : "Playing");
                            break;
                        case 'm':
                            player.Command("cycle", "mute");
                            Log(player.GetProperty("mute") == "yes" ? "Muted" : "Unmuted (needs --audio)");
                            break;
                        case 'i':
                            process.Refresh();
                            var cpu = process.TotalProcessorTime;
                            double cpuPct = (cpu - lastCpu).TotalMilliseconds
                                            / (lastWall.Elapsed.TotalMilliseconds * Environment.ProcessorCount) * 100;
                            lastCpu = cpu;
                            lastWall.Restart();
                            Log($"{player.Describe()}");
                            Log($"CPU {cpuPct:F1}% (since last I), RAM {process.WorkingSet64 / 1024 / 1024} MB working set, " +
                                $"{process.PrivateMemorySize64 / 1024 / 1024} MB private");
                            break;
                        case 'q':
                            requestQuit();
                            return;
                    }
                }
                catch (Exception ex) when (ex is ObjectDisposedException or MpvException)
                {
                    Log(ex.Message);
                }
            }
        })
        { IsBackground = true, Name = "keyboard" };
        thread.Start();
    }

    private static void Log(string message)
    {
        lock (LogGate)
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {message}");
    }
}
