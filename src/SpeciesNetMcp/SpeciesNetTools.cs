using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace SpeciesNetMcp;

[McpServerToolType]
public sealed class SpeciesNetTools(SpeciesNetClient speciesNet)
{
    private const string CacheFileName = "speciesnet-results.csv";
    private const string CountryHelp =
        "Optional ISO 3166-1 alpha-3 country code where the photos were taken, e.g. TWN. Excludes species that do not live there.";
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png"];

    [McpServerTool(Name = "identify_photo", ReadOnly = true)]
    [Description("Identify the wildlife species in one photo (works best on camera-trap photos). " +
                 "Returns the species, confidence, every detected animal/human/vehicle box with its own species, " +
                 "and the photo with the boxes drawn on it.")]
    public async Task<IEnumerable<ContentBlock>> IdentifyPhoto(
        [Description("Absolute path of a JPG or PNG photo on this computer.")] string path,
        [Description(CountryHelp)] string? country = null,
        [Description("Also return the photo with the boxes drawn on it.")] bool drawBoxes = true,
        CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new McpException($"File not found: {path}");
        var r = (await speciesNet.PredictAsync([path], NormalizeCountry(country), ct))[0];
        var boxes = r.Boxes ?? [];

        var text = new StringBuilder()
            .AppendLine(Describe(r))
            .AppendLine($"animals: {r.Animals}, humans: {r.Humans}, source: {r.Source}")
            .AppendLine()
            .AppendLine(boxes.Count == 0
                ? "No boxes (confidence ≥ 50%)."
                : "Boxes, confidence ≥ 50% (x, y, width, height are fractions of the image, origin top-left):");
        foreach (var b in boxes)
        {
            text.AppendLine(FormattableString.Invariant(
                $"- {b.Label} {b.Confidence:0.00}: {b.CommonName ?? "unclassified"}{(string.IsNullOrEmpty(b.ScientificName) ? "" : $" ({b.ScientificName})")} | x {b.X:0.000}, y {b.Y:0.000}, w {b.Width:0.000}, h {b.Height:0.000}"));
        }

        List<ContentBlock> content = [new TextContentBlock { Text = text.ToString() }];
        if (drawBoxes)
        {
            try
            {
                content.Add(ImageContentBlock.FromBytes(BoxPainter.Draw(path, boxes), "image/jpeg"));
            }
            catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException)
            {
                // The boxes are already in the text, so a missing native library only costs the picture.
                content.Add(new TextContentBlock
                {
                    Text = "Could not draw the boxes: SkiaSharp's native library failed to load. " +
                           "On Linux install libfontconfig1 and a font, e.g. `apt install libfontconfig1 fonts-dejavu-core`.",
                });
            }
        }
        return content;
    }

    [McpServerTool(Name = "scan_folder")]
    [Description("Identify every photo in a folder and its subfolders. Results are saved to " + CacheFileName +
                 " in that folder, so photos already identified are skipped: call again until remaining is 0. " +
                 "Returns how many photos show each species across the whole folder.")]
    public async Task<string> ScanFolder(
        [Description("Absolute path of the photo folder.")] string folder,
        [Description(CountryHelp)] string? country = null,
        [Description("Most new photos to identify in this call. On CPU each photo takes about 5-10 seconds.")] int limit = 50,
        CancellationToken ct = default)
    {
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder)) throw new McpException($"Folder not found: {folder}");
        country = NormalizeCountry(country);

        var cachePath = Path.Combine(folder, CacheFileName);
        var done = ReadCache(cachePath);
        var doneFiles = done.Select(r => r.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var todo = Directory.EnumerateFiles(folder, "*", System.IO.SearchOption.AllDirectories)
            .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Select(f => Path.GetRelativePath(folder, f))
            .Where(f => !doneFiles.Contains(f))
            .Order()
            .ToList();

        var processed = 0;
        // ponytail: no lock on the cache file; two scans of one folder at once would duplicate rows.
        foreach (var chunk in todo.Take(Math.Clamp(limit, 1, 1000)).Chunk(8))
        {
            var results = await speciesNet.PredictAsync(chunk.Select(f => Path.Combine(folder, f)).ToList(), country, ct);
            var rows = results.Select(r => r with { File = Path.GetRelativePath(folder, r.File) }).ToList();
            AppendCache(cachePath, rows); // after every chunk, so an interrupted scan resumes where it stopped
            done.AddRange(rows);
            processed += rows.Count;
        }

        var sb = new StringBuilder()
            .AppendLine($"Identified {processed} new photos. Done {done.Count} of {done.Count + todo.Count - processed}, remaining {todo.Count - processed}.")
            .AppendLine($"Results file: {cachePath}")
            .AppendLine()
            .AppendLine("Photos per species (most animals in a single photo):");
        foreach (var g in done.GroupBy(r => r.CommonName).OrderByDescending(g => g.Count()))
        {
            sb.AppendLine($"- {g.Key}{Scientific(g.First())}: {g.Count()} photos ({g.Max(r => r.Animals)})");
        }
        return sb.ToString();
    }

    [McpServerTool(Name = "find_photos", ReadOnly = true)]
    [Description("List photos in a folder already processed by scan_folder that show a species. " +
                 "Matches common or scientific name, partial and case-insensitive (e.g. 'muntjac', 'Macaca', 'human', 'blank').")]
    public string FindPhotos(
        [Description("The folder passed to scan_folder.")] string folder,
        [Description("Species to look for.")] string species,
        [Description("Lowest confidence to include, 0 to 1.")] float minScore = 0,
        [Description("Most photos to list.")] int limit = 50)
    {
        folder = Path.GetFullPath(folder);
        var cachePath = Path.Combine(folder, CacheFileName);
        if (!File.Exists(cachePath)) throw new McpException($"{folder} has not been scanned yet. Call scan_folder first.");

        var matches = ReadCache(cachePath)
            .Where(r => r.Score >= minScore &&
                        (r.CommonName.Contains(species, StringComparison.OrdinalIgnoreCase) ||
                         r.ScientificName.Contains(species, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.Score)
            .ToList();

        if (matches.Count == 0) return $"No photos matching '{species}'.";
        return $"{matches.Count} photos match '{species}'" + (matches.Count > limit ? $", showing the top {limit}" : "") + ":\n" +
               string.Join("\n", matches.Take(limit).Select(r => $"{Path.Combine(folder, r.File)} | {Describe(r)} | animals {r.Animals}"));
    }

    private static string Describe(PhotoResult r) => $"{r.CommonName}{Scientific(r)} {r.Score * 100:0}%";

    private static string Scientific(PhotoResult r) => r.ScientificName == "" ? "" : $" ({r.ScientificName})";

    private static string? NormalizeCountry(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return null;
        country = country.Trim().ToUpperInvariant();
        return country.Length == 3 && country.All(char.IsAsciiLetterUpper)
            ? country
            : throw new McpException("Country must be an ISO 3166-1 alpha-3 code, e.g. TWN.");
    }

    // --- CSV cache: opens in Excel (UTF-8 BOM), and doubles as the resume point of scan_folder. ---

    private const string Header = "file,common_name,scientific_name,score,source,animals,humans";

    private static List<PhotoResult> ReadCache(string path)
    {
        if (!File.Exists(path)) return [];
        using var parser = new TextFieldParser(path, Encoding.UTF8) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        parser.ReadLine(); // header

        var rows = new List<PhotoResult>();
        while (parser.ReadFields() is { Length: 7 } f)
        {
            rows.Add(new PhotoResult(f[0], f[1], f[2], float.Parse(f[3], CultureInfo.InvariantCulture), f[4], int.Parse(f[5]), int.Parse(f[6])));
        }
        return rows;
    }

    private static void AppendCache(string path, IEnumerable<PhotoResult> rows)
    {
        if (!File.Exists(path)) File.WriteAllText(path, Header + "\r\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.AppendAllLines(path, rows.Select(r => string.Join(",",
            Csv(r.File), Csv(r.CommonName), Csv(r.ScientificName), r.Score.ToString("0.####", CultureInfo.InvariantCulture),
            Csv(r.Source), r.Animals, r.Humans)), new UTF8Encoding(false));
    }

    private static string Csv(string s) => s.IndexOfAny([',', '"', '\r', '\n']) < 0 ? s : $"\"{s.Replace("\"", "\"\"")}\"";
}
