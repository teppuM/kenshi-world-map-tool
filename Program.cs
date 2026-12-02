using System.Runtime.InteropServices;

namespace KenshiWorldMapTool;

internal static class Program
{
    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--cli")
        {
            AttachConsole(-1); // attach to parent cmd/PowerShell if launched from a console
            return RunCli(args[1..]);
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }

    static int RunCli(string[] args)
    {
        try
        {
            var opt = new BuildOptions
            {
                KenshiDir = WorldMapBuilder.DetectKenshiInstall() ?? "",
                ClearLevelData = false,
                ClearFeatures = false,
                ClearFogFeatures = false,
                StripRoadPaint = false,
                WriteEmptyMod = true,
                WriteReKenshiJson = true
            };

            string NextVal(string flag, ref int idx)
            {
                if (idx + 1 >= args.Length)
                    throw new ArgumentException($"Missing value after {flag}.");
                return args[++idx];
            }

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--kenshi": opt.KenshiDir = NextVal("--kenshi", ref i); break;
                    case "--mod-name": opt.ModName = NextVal("--mod-name", ref i); break;
                    case "--out": opt.OutputDir = NextVal("--out", ref i); break;
                    case "--clear-leveldata": opt.ClearLevelData = true; break;
                    case "--clear-features": opt.ClearFeatures = true; break;
                    case "--clear-fog": opt.ClearFogFeatures = true; break;
                    case "--strip-roads": opt.StripRoadPaint = true; break;
                    case "--heightmap": opt.HeightmapInputPath = NextVal("--heightmap", ref i); break;
                    case "--all-clear":
                        opt.ClearLevelData = opt.ClearFeatures = opt.ClearFogFeatures = opt.StripRoadPaint = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown option: {args[i]}");
                }
            }

            WorldMapBuilder.Run(opt, msg => Console.WriteLine(msg));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
    }
}
