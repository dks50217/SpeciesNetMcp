using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace SpeciesNetMcp.Chat;

public sealed record ChatSettings(IList<McpClientTool> Tools, string UploadFolder);

/// <summary>One chat bubble as shown on screen.</summary>
public sealed class Bubble(ChatRole role)
{
    public ChatRole Role { get; } = role;
    public string Text { get; set; } = "";
    public string? Attachment { get; set; }
    public List<string> ToolCalls { get; } = [];
    public List<string> Images { get; } = [];
}

/// <summary>
/// Wraps an MCP tool so the model only gets the text result. Images (the photo with boxes) go straight
/// to the chat bubble: they are for the user, and as base64 they would cost the model ~100k tokens each.
/// </summary>
public sealed class ScreenTool(McpClientTool tool, McpClient mcp, Bubble bubble, Func<Action, Task> update)
    : DelegatingAIFunction(tool)
{
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken ct)
    {
        await update(() => bubble.ToolCalls.Add($"{Name}({string.Join(", ", arguments.Select(a => $"{a.Key}: {a.Value}"))})"));

        var result = await mcp.CallToolAsync(Name, arguments, cancellationToken: ct);

        await update(() => bubble.Images.AddRange(result.Content.OfType<ImageContentBlock>()
            .Select(i => $"data:{i.MimeType};base64,{Convert.ToBase64String(i.DecodedData.Span)}")));
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        return result.IsError == true ? "Tool error: " + text : text;
    }
}
