using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KenshiWorldMapTool;

public sealed class BuildOptions
{
    public string KenshiDir { get; set; } = "";
    public string ModName { get; set; } = "MyCustomWorld";
    public string OutputDir { get; set; } = "";
    public bool ClearBuildings { get; set; } = true;
    public bool ClearRoads { get; set; } = true;
    public bool ClearTowns { get; set; } = false;
    public bool ClearFeatures { get; set; } = true;
    public bool ClearFogFeatures { get; set; } = true;
    public bool StripRoadPaint { get; set; } = true;
    public string? HeightmapInputPath { get; set; }
    public bool WriteEmptyMod { get; set; } = true;
    public bool WriteReKenshiJson { get; set; } = true;
}

public sealed class BuildReport
{
    public int ZonesWritten { get; set; }
    public int BuildingsCleared { get; set; }
    public int TownsCleared { get; set; }
    public int RoadsRemoved { get; set; }
    public int OverlayTilesScanned { get; set; }
    public int OverlayTilesWritten { get; set; }
    public bool WroteFeatures { get; set; }
    public bool WroteFogFeatures { get; set; }
    public bool WroteHeightmap { get; set; }
    public bool WroteEmptyMod { get; set; }
    public bool WroteReKenshiJson { get; set; }
    public TimeSpan Elapsed { get; set; }
}

public static class WorldMapBuilder
{
    static readonly string[] BaseLayerNames = ["", "Newwworld", "Dialogue", "rebirth"];

    public static string? DetectKenshiInstall()
    {
        string[] candidates =
        [
            @"E:\SteamLibrary\steamapps\common\Kenshi",
            @"D:\SteamLibrary\steamapps\common\Kenshi",
            @"C:\Program Files (x86)\Steam\steamapps\common\Kenshi",
            @"G:\SteamLibrary\steamapps\common\Kenshi"
        ];
        foreach (string c in candidates)
            if (Directory.Exists(Path.Combine(c, "data", "newland", "land"))) return c;
        return null;
    }

    public static BuildReport Run(BuildOptions opt, Action<string> log, Action<int, int>? progress = null)
    {
        var sw = Stopwatch.StartNew();
        var rep = new BuildReport();

        string dataDir = Path.Combine(opt.KenshiDir, "data");
        if (!Directory.Exists(Path.Combine(dataDir, "newland", "land")))
            throw new DirectoryNotFoundException($"Could not find data/newland/land inside '{opt.KenshiDir}'.");

        string modName = string.IsNullOrWhiteSpace(opt.ModName) ? "MyCustomWorld" : opt.ModName.Trim();
        string outDir = string.IsNullOrWhiteSpace(opt.OutputDir)
            ? Path.Combine(opt.KenshiDir, "mods", modName)
            : opt.OutputDir.Trim();
        Directory.CreateDirectory(outDir);
        string folderLeaf = Path.GetFileName(outDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!string.IsNullOrEmpty(folderLeaf) && !string.Equals(folderLeaf, modName, StringComparison.OrdinalIgnoreCase))
        {
            log($"Note: Output folder name '{folderLeaf}' differs from Mod folder name '{modName}'. Rename the folder to '{modName}' when copying into Kenshi/mods so .mod and RE_Kenshi.json match.");
        }
        log($"Output folder: {outDir}");

        if (opt.ClearBuildings || opt.ClearRoads || opt.ClearTowns)
        {
            ClearZonesAndLevelData(dataDir, outDir, opt, rep, log);
        }

        if (opt.ClearFeatures)
        {
            string texDir = Path.Combine(outDir, "newland", "land", "textures");
            Directory.CreateDirectory(texDir);
            string featPath = Path.Combine(texDir, "features.dat");
            byte[] emptyFeat = new byte[8 + 4096 * 8];
            Encoding.ASCII.GetBytes("MF01", emptyFeat.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(emptyFeat.AsSpan(4, 4), 4096);
            File.WriteAllBytes(featPath, emptyFeat);
            rep.WroteFeatures = true;
            log($"Wrote empty features.dat ({emptyFeat.Length:N0} bytes) to newland/land/textures/features.dat.");
        }

        if (opt.ClearFogFeatures)
        {
            string texDir = Path.Combine(outDir, "newland", "land", "textures");
            Directory.CreateDirectory(texDir);
            string fogPath = Path.Combine(texDir, "fogfeatures.dat");
            byte[] emptyFog = new byte[8];
            Encoding.ASCII.GetBytes("FF02", emptyFog.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(emptyFog.AsSpan(4, 4), 0);
            File.WriteAllBytes(fogPath, emptyFog);
            rep.WroteFogFeatures = true;
            log("Wrote empty fogfeatures.dat (8 bytes) to newland/land/textures/fogfeatures.dat.");
        }

        if (opt.StripRoadPaint)
        {
            StripOverlayRoads(dataDir, outDir, rep, log, progress);
        }

        if (!string.IsNullOrWhiteSpace(opt.HeightmapInputPath))
        {
            if (!File.Exists(opt.HeightmapInputPath))
                throw new FileNotFoundException($"Heightmap file not found: {opt.HeightmapInputPath}");

            log($"Reading input heightmap: {Path.GetFileName(opt.HeightmapInputPath)}...");
            var (swW, swH, samples) = PngAndTiff.ReadHeightmap16(opt.HeightmapInputPath);
            log($"Loaded {swW} x {swH} 16-bit heightmap. Streaming 16385 x 16385 fullmap.tif in 64-row bands...");
            string tifPath = Path.Combine(outDir, "fullmap.tif");
            string tmpPath = tifPath + ".tmp";
            PngAndTiff.WriteFullmapTiff16Banded(tmpPath, swW, swH, samples, progress);
            File.Move(tmpPath, tifPath, overwrite: true);
            rep.WroteHeightmap = true;
            long tifBytes = new FileInfo(tifPath).Length;
            log($"Wrote fullmap.tif ({tifBytes:N0} bytes).");
        }

        if (opt.WriteEmptyMod)
        {
            string modFile = Path.Combine(outDir, $"{modName}.mod");
            if (!File.Exists(modFile))
            {
                FcsMinimal.WriteEmptyModV16(modFile);
                rep.WroteEmptyMod = true;
                log($"Wrote empty {modName}.mod so the game launcher lists this mod.");
            }
            else
            {
                log($"Kept existing {modName}.mod untouched.");
            }
        }

        if (opt.WriteReKenshiJson && rep.WroteHeightmap)
        {
            WriteOrMergeReKenshiJson(outDir, modName, log);
            rep.WroteReKenshiJson = true;
        }

        sw.Stop();
        rep.Elapsed = sw.Elapsed;
        log($"Done in {sw.Elapsed.TotalSeconds:F1} s.");
        return rep;
    }

    static void ClearZonesAndLevelData(string dataDir, string outDir, BuildOptions opt, BuildReport rep, Action<string> log)
    {
        string baseLevelRoot = Path.Combine(dataDir, "newland", "leveldata");
        string outLevelDir = Path.Combine(outDir, "leveldata");
        Directory.CreateDirectory(outLevelDir);

        // Merge base layers for zone files
        var zoneBuildings = new Dictionary<string, Dictionary<string, FcsMinimal.InstanceEntry>>(StringComparer.OrdinalIgnoreCase);
        var zoneNextId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var zoneSlots = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

        // Merge base layers for leveldata.level
        var townLists = new Dictionary<string, (string Name, Dictionary<string, FcsMinimal.InstanceEntry> Instances)>(StringComparer.Ordinal);
        var roads = new Dictionary<string, (string Name, bool Removed)>(StringComparer.Ordinal);

        foreach (string layer in BaseLayerNames)
        {
            string layerDir = string.IsNullOrEmpty(layer) ? baseLevelRoot : Path.Combine(baseLevelRoot, layer);
            if (!Directory.Exists(layerDir)) continue;

            if (opt.ClearBuildings)
            {
                foreach (string zPath in Directory.EnumerateFiles(layerDir, "zone.*.zone"))
                {
                    string fileName = Path.GetFileName(zPath);
                    var parsed = FcsMinimal.ReadFile(zPath, readTrailingZoneSlots: true);
                    zoneNextId[fileName] = parsed.NextId;
                    zoneSlots[fileName] = parsed.TrailingSlots;

                    if (!zoneBuildings.TryGetValue(fileName, out var instMap))
                        zoneBuildings[fileName] = instMap = new Dictionary<string, FcsMinimal.InstanceEntry>(StringComparer.Ordinal);

                    foreach (var rec in parsed.Records)
                    {
                        if (rec.StringId != FcsMinimal.BuildingListId) continue;
                        foreach (var inst in rec.Instances)
                        {
                            if (string.IsNullOrEmpty(inst.Target)) instMap.Remove(inst.Id);
                            else instMap[inst.Id] = inst;
                        }
                    }
                }
            }

            if (opt.ClearTowns || opt.ClearRoads)
            {
                string levelPath = Path.Combine(layerDir, "leveldata.level");
                if (File.Exists(levelPath))
                {
                    var parsed = FcsMinimal.ReadFile(levelPath, readTrailingZoneSlots: false);
                    foreach (var rec in parsed.Records)
                    {
                        if (opt.ClearTowns && rec.Type == FcsMinimal.TypeTownInstanceList)
                        {
                            if (!townLists.TryGetValue(rec.StringId, out var entry))
                                townLists[rec.StringId] = entry = (rec.Name, new Dictionary<string, FcsMinimal.InstanceEntry>(StringComparer.Ordinal));

                            foreach (var inst in rec.Instances)
                            {
                                if (string.IsNullOrEmpty(inst.Target)) entry.Instances.Remove(inst.Id);
                                else entry.Instances[inst.Id] = inst;
                            }
                        }
                        else if (opt.ClearRoads && rec.Type == FcsMinimal.TypeRoad)
                        {
                            bool isRemoved = rec.Bools.TryGetValue(FcsMinimal.RemovedKey, out bool rem) && rem;
                            if (isRemoved) roads.Remove(rec.StringId);
                            else roads[rec.StringId] = (rec.Name, false);
                        }
                    }
                }
            }
        }

        // Write clearing zone files
        if (opt.ClearBuildings)
        {
            foreach (var (fileName, instMap) in zoneBuildings.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (instMap.Count == 0) continue;
                var outRec = new FcsMinimal.RecordEntry
                {
                    Type = FcsMinimal.TypeInstanceCollection,
                    Name = "0",
                    StringId = FcsMinimal.BuildingListId
                };
                foreach (var inst in instMap.Values)
                {
                    outRec.Instances.Add(new FcsMinimal.InstanceEntry
                    {
                        Id = inst.Id,
                        Target = "",
                        Position = inst.Position,
                        Rotation = inst.Rotation
                    });
                }
                FcsMinimal.WriteV15File(
                    Path.Combine(outLevelDir, fileName),
                    zoneNextId.GetValueOrDefault(fileName),
                    [outRec],
                    zoneSlots.GetValueOrDefault(fileName) ?? []);
                rep.ZonesWritten++;
                rep.BuildingsCleared += instMap.Count;
            }
        }

        // Write clearing leveldata.level when towns or roads are cleared
        if (opt.ClearTowns || opt.ClearRoads)
        {
            var outLevelRecs = new List<FcsMinimal.RecordEntry>();
            if (opt.ClearTowns)
            {
                foreach (var (sid, (name, instMap)) in townLists)
                {
                    if (instMap.Count == 0) continue;
                    var outRec = new FcsMinimal.RecordEntry
                    {
                        Type = FcsMinimal.TypeTownInstanceList,
                        Name = name,
                        StringId = sid
                    };
                    foreach (var inst in instMap.Values)
                    {
                        outRec.Instances.Add(new FcsMinimal.InstanceEntry
                        {
                            Id = inst.Id,
                            Target = "",
                            Position = inst.Position,
                            Rotation = inst.Rotation
                        });
                        rep.TownsCleared++;
                    }
                    outLevelRecs.Add(outRec);
                }
            }

            if (opt.ClearRoads)
            {
                foreach (var (sid, (name, _)) in roads)
                {
                    var outRec = new FcsMinimal.RecordEntry
                    {
                        Type = FcsMinimal.TypeRoad,
                        Name = name,
                        StringId = sid
                    };
                    outRec.Bools[FcsMinimal.RemovedKey] = true;
                    outLevelRecs.Add(outRec);
                    rep.RoadsRemoved++;
                }
            }

            FcsMinimal.WriteV15File(Path.Combine(outLevelDir, "leveldata.level"), 0, outLevelRecs);
        }

        log($"Cleared {rep.BuildingsCleared:N0} buildings across {rep.ZonesWritten} zones, {rep.TownsCleared:N0} town placements, and {rep.RoadsRemoved:N0} roads.");
    }

    static void StripOverlayRoads(
        string dataDir, string outDir, BuildReport rep, Action<string> log, Action<int, int>? progress)
    {
        string srcDir = Path.Combine(dataDir, "newland", "land", "overlaymaps");
        string dstDir = Path.Combine(outDir, "newland", "land", "overlaymaps");
        Directory.CreateDirectory(dstDir);

        string[] files = Directory.GetFiles(srcDir, "new_overlay.*.png");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        rep.OverlayTilesScanned = files.Length;
        log($"Scanning {files.Length} ground overlay tiles for road paint (non-premultiplied RGBA)...");

        int done = 0;
        int written = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 1) }, file =>
        {
            try
            {
                var png = PngAndTiff.ReadPng(file);
                if (png.BitDepth != 8 || png.ColorType != 6)
                {
                    log($"Skipped {Path.GetFileName(file)} (expected 8-bit RGBA, found {png.BitDepth}-bit colorType {png.ColorType}).");
                    return;
                }

                bool hadRoad = false;
                byte[] px = png.Pixels;
                for (int i = 3; i < px.Length; i += 4)
                {
                    if (px[i] != 0)
                    {
                        px[i] = 0;
                        hadRoad = true;
                    }
                }

                if (hadRoad)
                {
                    string outFile = Path.Combine(dstDir, Path.GetFileName(file));
                    PngAndTiff.WritePngRgba8(outFile, png.Width, png.Height, px);
                    Interlocked.Increment(ref written);
                }
            }
            finally
            {
                int d = Interlocked.Increment(ref done);
                progress?.Invoke(d, files.Length);
            }
        });

        rep.OverlayTilesWritten = written;
        log($"Stripped road paint from {written} of {files.Length} overlay tiles (grass and dirt channels preserved).");
    }

    static void WriteOrMergeReKenshiJson(string outDir, string modName, Action<string> log)
    {
        string jsonPath = Path.Combine(outDir, "RE_Kenshi.json");
        JsonObject root;
        if (File.Exists(jsonPath))
        {
            root = JsonNode.Parse(File.ReadAllText(jsonPath))?.AsObject() ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        if (root["FileRebinds"] is not JsonObject rebinds)
        {
            rebinds = new JsonObject();
            root["FileRebinds"] = rebinds;
        }

        string target = $"$(modroot \"{modName}\")/fullmap.tif";
        rebinds[@"data\newland/land\fullmap.tif"] = target;
        rebinds["./data/newland/land/fullmap.tif"] = target;
        rebinds["data/newland/land/fullmap.tif"] = target;
        rebinds["./data/newland//land/fullmap.tif"] = target;

        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(jsonPath, root.ToJsonString(opts) + "\n", new UTF8Encoding(false));
        log("Wrote RE_Kenshi.json heightmap rebinds (existing entries preserved if present).");
    }
}
