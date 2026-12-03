using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

namespace SpeciesNetMcp;

public sealed class SpeciesNetOptions
{
    public string BaseUrl { get; set; } = "http://localhost:8000";

    /// <summary>
    /// The host folder mounted into the SpeciesNet container (PHOTOS_DIR in docker-compose.yml).
    /// Leave empty when the SpeciesNet server runs directly on this machine and can read host paths.
    /// </summary>
    public string? HostRoot { get; set; }

    public string ContainerRoot { get; set; } = "/photos";
}

/// <summary>One identified photo. <see cref="File"/> is whatever path the caller passed in.
/// <see cref="Boxes"/> is null for rows read back from the CSV cache.</summary>
public sealed record PhotoResult(
    string File, string CommonName, string ScientificName, float Score, string Source, int Animals, int Humans,
    IReadOnlyList<Box>? Boxes = null);

/// <summary>A detection box; position and size are fractions of the image (0-1), origin top-left.</summary>
public sealed record Box(
    string Label, float Confidence, string? CommonName, string? ScientificName, float X, float Y, float Width, float Height);

/// <summary>Client for the SpeciesNet 5.x server (POST /predict).</summary>
public sealed class SpeciesNetClient(HttpClient http, IOptions<SpeciesNetOptions> options)
{
    // ponytail: fixed threshold for counting boxes; expose it if people disagree with the counts.
    private const float CountThreshold = 0.5f;
    private const string WholeImageLabel = "whole_image_classification";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SpeciesNetOptions _options = options.Value;

    public async Task<List<PhotoResult>> PredictAsync(IReadOnlyList<string> paths, string? country, CancellationToken ct)
    {
        var serverPaths = paths.ToDictionary(ToServerPath, p => p);
        var request = new { Instances = serverPaths.Keys.Select(p => new { Filepath = p, Country = country }) };

        Response result;
        try
        {
            using var response = await http.PostAsJsonAsync("predict", request, Json, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new McpException($"SpeciesNet returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
            }
            result = await response.Content.ReadFromJsonAsync<Response>(Json, ct)
                     ?? throw new McpException("SpeciesNet returned an empty response.");
        }
        catch (HttpRequestException)
        {
            throw new McpException($"SpeciesNet server is not reachable at {_options.BaseUrl}. Start it with `docker compose up -d`.");
        }

        return result.Predictions.Select(p => ToResult(serverPaths[p.Filepath], p)).ToList();
    }

    private string ToServerPath(string hostPath)
    {
        var full = Path.GetFullPath(hostPath);
        if (string.IsNullOrWhiteSpace(_options.HostRoot)) return full;

        var root = Path.GetFullPath(_options.HostRoot).TrimEnd('\\', '/');
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new McpException($"{full} is outside the folder SpeciesNet can see ({root}). Change PHOTOS_DIR and restart the container.");
        }
        return _options.ContainerRoot.TrimEnd('/') + full[root.Length..].Replace('\\', '/');
    }

    private static PhotoResult ToResult(string file, Prediction p)
    {
        if (p.Failures is { Count: > 0 })
        {
            return new PhotoResult(file, "error", "", 0, "failed: " + string.Join("+", p.Failures), 0, 0);
        }

        var detections = p.Detections ?? [];
        // Headline: the whole-image pseudo-detection if present, else the most confident classified box.
        var primary = detections
            .Where(d => d.ProcessedClassification is not null)
            .OrderByDescending(d => d.Label == WholeImageLabel)
            .ThenByDescending(d => d.Conf)
            .FirstOrDefault()?.ProcessedClassification;

        var boxes = detections
            .Where(d => d.Label != WholeImageLabel && d.Conf >= CountThreshold && d.Bbox is { Count: 4 })
            .OrderByDescending(d => d.Conf)
            .Select(ToBox)
            .ToList();

        var (common, scientific) = primary is null ? ("blank", "") : ParseLabel(primary.Class);
        return new PhotoResult(
            file, common, scientific,
            primary?.Score ?? 0,
            primary?.Source ?? "no detection",
            boxes.Count(b => b.Label == "animal"),
            boxes.Count(b => b.Label == "human"),
            boxes);
    }

    private static Box ToBox(Detection d)
    {
        var (common, scientific) = d.ProcessedClassification is { } c ? ParseLabel(c.Class) : (null, null);
        return new Box(d.Label, d.Conf, common, scientific, d.Bbox![0], d.Bbox[1], d.Bbox[2], d.Bbox[3]);
    }

    /// <summary>Parses "uuid;class;order;family;genus;species;common name".</summary>
    internal static (string Common, string Scientific) ParseLabel(string raw)
    {
        var parts = raw.Split(';');
        if (parts.Length < 7) return (raw, "");

        var scientific = parts[4] != "" && parts[5] != ""
            ? $"{parts[4]} {parts[5]}"
            : parts[1..5].Reverse().FirstOrDefault(s => s != "") ?? "";
        return (parts[6], scientific == "" ? "" : char.ToUpperInvariant(scientific[0]) + scientific[1..]);
    }

    private sealed record Response(List<Prediction> Predictions);
    private sealed record Prediction(string Filepath, List<string>? Failures, List<Detection>? Detections);
    private sealed record Detection(string Label, float Conf, List<float>? Bbox, Classification? ProcessedClassification);
    private sealed record Classification(string Class, float Score, string Source);
}
