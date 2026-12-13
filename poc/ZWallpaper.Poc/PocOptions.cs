using System.Globalization;
using ZWallpaper.Desktop;

namespace ZWallpaper.Poc;

internal sealed class PocOptions
{
    public string? VideoPath { get; private set; }
    public int MonitorIndex { get; private set; }
    public bool Span { get; private set; }
    public string Fit { get; private set; } = "fill";
    public bool Audio { get; private set; }
    public int Volume { get; private set; } = 50;
    public AttachMode Attach { get; private set; } = AttachMode.Auto;
    public bool Layered { get; private set; } = true;
    public bool NoFlip { get; private set; }
    public bool Diag { get; private set; }
    public bool ListMonitorsOnly { get; private set; }
    public bool FullscreenCheck { get; private set; }
    public string LogLevel { get; private set; } = "warn";
    public double? DurationSeconds { get; private set; }
    public Dictionary<string, string> MpvOptions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static void PrintUsage() => Console.WriteLine(
        """
        Usage:
          ZWallpaper.Poc <video-file> [options]
          ZWallpaper.Poc --monitors          list monitors and exit
          ZWallpaper.Poc --diag              print the desktop window tree and exit
          ZWallpaper.Poc --fullscreen        show which monitors a fullscreen app covers right now

        Options:
          --monitor <n>                 monitor index from --monitors (default 0 = primary)
          --span                        one video stretched across all monitors
          --fit fill|fit|stretch        fill = crop to cover (default), fit = letterbox
          --audio                       play the video's sound (off by default)
          --volume <0-100>              default 50
          --log fatal|error|warn|info|v mpv log level (default warn)
          --duration <seconds>          quit automatically (for scripted tests)
          --mpv <name>=<value>          extra mpv option, repeatable (for experiments)

        Debug switches (for when the video doesn't show up):
          --diag                        also print the window tree before/after attaching
          --attach auto|progman|workerw parent window on Windows 11 24H2+ (default auto)
          --no-layered                  don't add WS_EX_LAYERED on 24H2+
          --no-flip                     use mpv's d3d11-flip=no (older present model)

        Keys while running:  P pause/resume   M mute   I info   Q quit (or Ctrl+C)
        """);

    public static bool TryParse(string[] args, out PocOptions options, out string? error)
    {
        options = new PocOptions();
        error = null;
        if (args.Length == 0)
            return false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");

            try
            {
                switch (a.ToLowerInvariant())
                {
                    case "-h" or "--help" or "/?":
                        return false;
                    case "--monitors": options.ListMonitorsOnly = true; break;
                    case "--fullscreen": options.FullscreenCheck = true; break;
                    case "--diag": options.Diag = true; break;
                    case "--span": options.Span = true; break;
                    case "--audio": options.Audio = true; break;
                    case "--no-layered": options.Layered = false; break;
                    case "--no-flip": options.NoFlip = true; break;
                    case "--monitor": options.MonitorIndex = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--volume": options.Volume = Math.Clamp(int.Parse(Next(), CultureInfo.InvariantCulture), 0, 100); break;
                    case "--log": options.LogLevel = Next(); break;
                    case "--duration": options.DurationSeconds = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--mpv":
                    {
                        var kv = Next();
                        int eq = kv.IndexOf('=');
                        if (eq <= 0)
                            throw new ArgumentException("--mpv needs name=value");
                        options.MpvOptions[kv[..eq]] = kv[(eq + 1)..];
                        break;
                    }
                    case "--fit":
                        options.Fit = Next().ToLowerInvariant();
                        if (options.Fit is not ("fill" or "fit" or "stretch"))
                            throw new ArgumentException("--fit must be fill, fit or stretch");
                        break;
                    case "--attach":
                        options.Attach = Enum.Parse<AttachMode>(Next(), ignoreCase: true);
                        break;
                    default:
                        if (a.StartsWith('-'))
                            throw new ArgumentException($"Unknown option {a}");
                        if (options.VideoPath is not null)
                            throw new ArgumentException("Only one video file can be given");
                        options.VideoPath = Path.GetFullPath(a);
                        break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                error = ex.Message;
                return false;
            }
        }

        if (options.VideoPath is null && !options.Diag && !options.ListMonitorsOnly && !options.FullscreenCheck)
        {
            error = "No video file given.";
            return false;
        }
        if (options.VideoPath is not null && !File.Exists(options.VideoPath))
        {
            error = $"File not found: {options.VideoPath}";
            return false;
        }
        return true;
    }
}
