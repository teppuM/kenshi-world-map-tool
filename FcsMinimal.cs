using System.Numerics;
using System.Text;

namespace KenshiWorldMapTool;

/// <summary>
/// Minimal clean-room reader and writer for Kenshi FCS V15/V16/V17 files,
/// zone files (.zone with trailing slot table), and leveldata.level.
/// </summary>
public static class FcsMinimal
{
    public const int TypeInstanceCollection = 30;
    public const int TypeTownInstanceList = 38;
    public const int TypeRoad = 53;
    public const string BuildingListId = "0-buildinglist";
    public const string RemovedKey = "REMOVED";

    public sealed class InstanceEntry
    {
        public string Id { get; set; } = "";
        public string Target { get; set; } = "";
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; } = Quaternion.Identity;
        public List<string> States { get; } = new();
    }

    public sealed class RecordEntry
    {
        public int Type { get; set; }
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string StringId { get; set; } = "";
        public uint Flags { get; set; }
        public Dictionary<string, bool> Bools { get; } = new();
        public List<InstanceEntry> Instances { get; } = new();
    }

    public sealed class ParsedFile
    {
        public int FileType { get; set; }
        public int NextId { get; set; }
        public List<RecordEntry> Records { get; } = new();
        public List<int> TrailingSlots { get; } = new();
    }

    static string ReadStr(BinaryReader r)
    {
        int len = r.ReadInt32();
        if (len <= 0) return "";
        byte[] bytes = r.ReadBytes(len);
        return Encoding.Latin1.GetString(bytes);
    }

    static void WriteStr(BinaryWriter w, string s)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(s);
        w.Write(bytes.Length);
        if (bytes.Length > 0) w.Write(bytes);
    }

    public static ParsedFile ReadFile(string path, bool readTrailingZoneSlots)
    {
        using var fs = File.OpenRead(path);
        using var r = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);
        var file = new ParsedFile();
        file.FileType = r.ReadInt32();

        if (file.FileType == 17)
        {
            int headerLen = r.ReadInt32();
            fs.Position += headerLen;
        }
        else if (file.FileType == 16)
        {
            r.ReadInt32(); // version
            ReadStr(r);    // author
            ReadStr(r);    // description
            ReadStr(r);    // dependencies
            ReadStr(r);    // references
        }
        else if (file.FileType != 15)
        {
            throw new InvalidDataException($"Unsupported FCS file type {file.FileType} in {path}");
        }

        file.NextId = r.ReadInt32();
        int recCount = r.ReadInt32();
        for (int i = 0; i < recCount; i++)
        {
            r.ReadUInt32(); // byteSize
            var rec = new RecordEntry
            {
                Type = r.ReadInt32(),
                Id = r.ReadInt32(),
                Name = ReadStr(r),
                StringId = ReadStr(r),
                Flags = r.ReadUInt32()
            };

            // 7 typed maps: bool, float, int, vec3, vec4, string, filename
            int boolCount = r.ReadInt32();
            for (int k = 0; k < boolCount; k++)
            {
                string key = ReadStr(r);
                bool val = r.ReadByte() != 0;
                rec.Bools[key] = val;
            }
            int floatCount = r.ReadInt32();
            for (int k = 0; k < floatCount; k++) { ReadStr(r); r.ReadSingle(); }
            int intCount = r.ReadInt32();
            for (int k = 0; k < intCount; k++) { ReadStr(r); r.ReadInt32(); }
            int v3Count = r.ReadInt32();
            for (int k = 0; k < v3Count; k++) { ReadStr(r); r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); }
            int v4Count = r.ReadInt32();
            for (int k = 0; k < v4Count; k++) { ReadStr(r); r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); r.ReadSingle(); }
            int strCount = r.ReadInt32();
            for (int k = 0; k < strCount; k++) { ReadStr(r); ReadStr(r); }
            int fnCount = r.ReadInt32();
            for (int k = 0; k < fnCount; k++) { ReadStr(r); ReadStr(r); }

            // References
            int catCount = r.ReadInt32();
            for (int c = 0; c < catCount; c++)
            {
                ReadStr(r);
                int refCount = r.ReadInt32();
                for (int j = 0; j < refCount; j++)
                {
                    ReadStr(r);
                    r.ReadInt32(); r.ReadInt32(); r.ReadInt32();
                }
            }

            // Instances
            int instCount = r.ReadInt32();
            for (int j = 0; j < instCount; j++)
            {
                var inst = new InstanceEntry
                {
                    Id = ReadStr(r),
                    Target = ReadStr(r),
                    Position = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())
                };
                float qw = r.ReadSingle(), qx = r.ReadSingle(), qy = r.ReadSingle(), qz = r.ReadSingle();
                inst.Rotation = new Quaternion(qx, qy, qz, qw);
                int stCount = r.ReadInt32();
                for (int s = 0; s < stCount; s++) inst.States.Add(ReadStr(r));
                rec.Instances.Add(inst);
            }

            file.Records.Add(rec);
        }

        if (readTrailingZoneSlots && fs.Position + 4 <= fs.Length)
        {
            int slotCount = r.ReadInt32();
            for (int s = 0; s < slotCount && fs.Position + 4 <= fs.Length; s++)
                file.TrailingSlots.Add(r.ReadInt32());
        }

        return file;
    }

    public static void WriteV15File(string path, int nextId, IReadOnlyList<RecordEntry> records, IReadOnlyList<int>? trailingZoneSlots = null)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);
        w.Write(15); // V15
        w.Write(nextId);
        w.Write(records.Count);

        foreach (var rec in records)
        {
            using var ms = new MemoryStream();
            using (var rw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                rw.Write(rec.Type);
                rw.Write(rec.Id);
                WriteStr(rw, rec.Name);
                WriteStr(rw, rec.StringId);
                rw.Write(rec.Flags);

                // Bools
                rw.Write(rec.Bools.Count);
                foreach (var kv in rec.Bools)
                {
                    WriteStr(rw, kv.Key);
                    rw.Write((byte)(kv.Value ? 1 : 0));
                }
                // Empty float, int, vec3, vec4, string, filename maps + empty references
                rw.Write(0); rw.Write(0); rw.Write(0); rw.Write(0); rw.Write(0); rw.Write(0);
                rw.Write(0);

                // Instances
                rw.Write(rec.Instances.Count);
                foreach (var inst in rec.Instances)
                {
                    WriteStr(rw, inst.Id);
                    WriteStr(rw, inst.Target);
                    rw.Write(inst.Position.X); rw.Write(inst.Position.Y); rw.Write(inst.Position.Z);
                    rw.Write(inst.Rotation.W); rw.Write(inst.Rotation.X); rw.Write(inst.Rotation.Y); rw.Write(inst.Rotation.Z);
                    rw.Write(inst.States.Count);
                    foreach (var st in inst.States) WriteStr(rw, st);
                }
            }

            byte[] body = ms.ToArray();
            w.Write((uint)(body.Length + 4));
            w.Write(body);
        }

        if (trailingZoneSlots != null)
        {
            w.Write(trailingZoneSlots.Count);
            foreach (int slot in trailingZoneSlots) w.Write(slot);
        }
    }

    public static void WriteEmptyModV16(string path)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);
        w.Write(16); // V16
        w.Write(1);  // version
        w.Write(0); w.Write(0); w.Write(0); w.Write(0); // 4 empty strings
        w.Write(10); // nextId
        w.Write(0);  // recordCount
    }
}
