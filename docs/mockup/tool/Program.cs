using System.IO.Compression;
using System.Text.Json;
using Lumina;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;
using PfSearch.Core.Jobs;

// Reads the job and role icons (and the job names) the mockup draws from the game, and works out each set of accepted
// jobs' icons the way the plugin does (JobIconSet: a role icon for a whole role, job icons for the rest).
var sqpack = args[0];
var outDir = args[1];
Directory.CreateDirectory(Path.Combine(outDir, "icons"));
var game = new GameData(sqpack, new LuminaOptions { PanicOnSheetChecksumMismatch = false });

// Same ids as PfSearch/Windows/JobIconRenderer.cs.
const uint JobIconBase = 62100;
uint RoleIcon(PartyRole role) => role switch { PartyRole.Tank => 62581, PartyRole.Healer => 62582, _ => 62583 };

var classJobs = game.GetExcelSheet<ClassJob>()!;
var jobs = new Dictionary<string, object>();
var needed = new HashSet<uint>();
foreach (var code in JobCatalog.PfSearchJobCodes)
{
    JobCatalog.TryGetByCode(code, out var job);
    var name = classJobs.GetRow(job!.ClassJobId).Name.ExtractText();
    jobs[code] = new { icon = JobIconBase + job.ClassJobId, name = $"{char.ToUpperInvariant(name[0])}{name[1..]}" };
    needed.Add(JobIconBase + job.ClassJobId);
}

// The accepted-job sets mockup.html's slots use, keyed by their codes joined with "/".
string[][] sets =
[
    ["PLD"], ["DRK", "GNB"], ["WHM"], ["SCH", "SGE"], ["SAM"], ["VPR", "MCH"], ["BRD", "MCH", "DNC"],
    ["BLM", "SMN", "RDM", "PCT"], ["PLD", "WAR", "DRK", "GNB"], ["WHM", "SCH", "AST", "SGE"],
    ["WHM", "AST"], ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"], ["GNB", "WAR"],
    ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR", "BRD", "MCH", "DNC", "BLM", "SMN", "RDM", "PCT"],
];
var icons = new Dictionary<string, object>();
foreach (var set in sets)
{
    icons[string.Join("/", set)] = JobIconSet.For(set).Select(t => t.Role is { } role
        ? new { icon = RoleIcon(role), tip = $"Any {JobIconSet.RoleLabel(role)} ({string.Join("/", JobIconSet.JobsOf(role))})" }
        : new { icon = JobIconBase + t.Job!.ClassJobId, tip = t.Job.Code }).ToList();
}

foreach (var role in new[] { PartyRole.Tank, PartyRole.Healer, PartyRole.Dps })
{
    needed.Add(RoleIcon(role));
}

foreach (var id in needed)
{
    var folder = id / 1000 * 1000;
    var tex = game.GetFile<TexFile>($"ui/icon/{folder:D6}/{id:D6}_hr1.tex") ?? game.GetFile<TexFile>($"ui/icon/{folder:D6}/{id:D6}.tex");
    if (tex == null)
    {
        Console.Error.WriteLine($"no icon {id}");
        continue;
    }

    File.WriteAllBytes(Path.Combine(outDir, "icons", $"{id}.png"), Png(tex.Header.Width, tex.Header.Height, tex.ImageData));
}

// The textures of the game's Party Finder list (ui/uld/LFG.uld), and its duty categories' icons in the order of their tabs.
string[] textures = ["LFG", "LFG2", "PartyFinder", "CircleButtons", "ToggleButton"];
uint[] categories = [61807, 61801, 61803, 61804, 61802, 61832, 61806, 61820, 61809, 61808, 61819, 61815, 61824, 61837, 61846];
foreach (var (path, name) in textures.Select(t => ($"ui/uld/{t}_hr1.tex", $"uld-{t}"))
    .Concat(categories.Select(id => ($"ui/icon/{id / 1000 * 1000:D6}/{id:D6}_hr1.tex", $"{id}"))))
{
    if (game.GetFile<TexFile>(path) is not { } tex)
    {
        Console.Error.WriteLine($"no texture {path}");
        continue;
    }

    File.WriteAllBytes(Path.Combine(outDir, "icons", $"{name}.png"), Png(tex.Header.Width, tex.Header.Height, tex.ImageData));
}

File.WriteAllText(Path.Combine(outDir, "data.js"), "window.GAME = " + JsonSerializer.Serialize(new { jobs, icons }) + ";");
Console.Error.WriteLine($"{needed.Count} icons, {sets.Length} job sets");

// BGRA8 -> PNG (RGBA), no image library needed.
static byte[] Png(int w, int h, byte[] bgra)
{
    var raw = new byte[h * ((w * 4) + 1)];
    for (var y = 0; y < h; y++)
    {
        for (var x = 0; x < w; x++)
        {
            var s = ((y * w) + x) * 4;
            var d = (y * ((w * 4) + 1)) + 1 + (x * 4);
            raw[d] = bgra[s + 2];
            raw[d + 1] = bgra[s + 1];
            raw[d + 2] = bgra[s];
            raw[d + 3] = bgra[s + 3];
        }
    }

    using var ms = new MemoryStream();
    ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
    var ihdr = new byte[13];
    BigEndian(ihdr, 0, (uint)w);
    BigEndian(ihdr, 4, (uint)h);
    ihdr[8] = 8;
    ihdr[9] = 6;
    Chunk(ms, "IHDR", ihdr);
    using (var z = new MemoryStream())
    {
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true))
        {
            zs.Write(raw);
        }

        Chunk(ms, "IDAT", z.ToArray());
    }

    Chunk(ms, "IEND", []);
    return ms.ToArray();
}

static void BigEndian(byte[] b, int o, uint v)
{
    b[o] = (byte)(v >> 24);
    b[o + 1] = (byte)(v >> 16);
    b[o + 2] = (byte)(v >> 8);
    b[o + 3] = (byte)v;
}

static void Chunk(Stream s, string type, byte[] data)
{
    var len = new byte[4];
    BigEndian(len, 0, (uint)data.Length);
    s.Write(len);
    var typed = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
    s.Write(typed);
    var crc = new byte[4];
    BigEndian(crc, 0, Crc(typed));
    s.Write(crc);
}

static uint Crc(byte[] d)
{
    var c = 0xFFFFFFFF;
    foreach (var b in d)
    {
        c ^= b;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
    }

    return ~c;
}
