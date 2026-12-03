using System.ClientModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace SpeciesNetMcp.Desktop;

public partial class MainWindow : Window
{
    private const string Instructions = """
        You help people identify wildlife in photos, especially camera-trap photos, with the SpeciesNet tools.
        When the user attaches a photo, its absolute path is in the message: call identify_photo with it.
        The tool's photo with boxes is shown to the user automatically, so just summarise the result.
        For folders, call scan_folder repeatedly until remaining is 0 before answering, then use find_photos for specifics.
        If the user mentions where the photos were taken, pass the ISO 3166-1 alpha-3 country code (Taiwan is TWN).
        Give species names in the user's language, followed by the scientific name. Reply in the user's language.
        Plain text only, no markdown.
        """;

    private static readonly string[] PhotoExtensions = [".jpg", ".jpeg", ".png"];

    private readonly List<ChatMessage> _history = [new(ChatRole.System, Instructions)];
    private IChatClient? _chat;
    private McpClient? _mcp;
    private IList<McpClientTool> _tools = [];
    private string? _hostRoot, _attachment;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += async (_, _) => await ConnectAsync();
        Closed += async (_, _) => { if (_mcp is not null) await _mcp.DisposeAsync(); };
    }

    private async Task ConnectAsync()
    {
        try
        {
            var config = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
                .AddUserSecrets<MainWindow>(optional: true)
                .AddEnvironmentVariables()
                .Build();

            // LLM: any OpenAI-compatible endpoint. The model reads the MCP tools' descriptions and picks one.
            var endpoint = config["Chat:Endpoint"];
            var apiKey = config["Chat:ApiKey"] is { Length: > 0 } key ? key
                : config["OPENAI_API_KEY"] is { Length: > 0 } envKey ? envKey
                : !string.IsNullOrEmpty(endpoint) ? "unused" // local servers such as Ollama take no key
                : throw new InvalidOperationException("No API key. Run `dotnet user-secrets set Chat:ApiKey <key>` or set OPENAI_API_KEY.");
            var options = new OpenAI.OpenAIClientOptions();
            if (!string.IsNullOrEmpty(endpoint)) options.Endpoint = new Uri(endpoint);
            var model = config["Chat:Model"] ?? "gpt-5-mini";
            _chat = new OpenAI.Chat.ChatClient(model, new ApiKeyCredential(apiKey), options)
                .AsIChatClient().AsBuilder().UseFunctionInvocation().Build();

            // MCP: start the server as a child process and talk to it over stdio.
            _hostRoot = config["SpeciesNet:HostRoot"] is { Length: > 0 } root ? Path.GetFullPath(root) : null;
            var transport = new StdioClientTransportOptions
            {
                Name = "SpeciesNetMcp",
                Command = "dotnet",
                Arguments = ["run", "--project", FindServerProject()],
            };
            if (_hostRoot is not null) transport.EnvironmentVariables = new Dictionary<string, string?> { ["SpeciesNet__HostRoot"] = _hostRoot };
            _mcp = await McpClient.CreateAsync(new StdioClientTransport(transport));
            _tools = await _mcp.ListToolsAsync();

            Status.Text = $"{model} · {_tools.Count} tools";
            SendButton.IsEnabled = true;
            Input.Focus();
        }
        catch (Exception ex)
        {
            Status.Text = "Not connected: " + ex.Message;
            Status.Foreground = Brushes.Firebrick;
        }
    }

    private async void OnSend(object? sender, RoutedEventArgs e)
    {
        var text = Input.Text?.Trim() ?? "";
        if (_chat is null || _mcp is null || (text == "" && _attachment is null)) return;

        Hint.IsVisible = false;
        var user = AddBubble(user: true);
        if (_attachment is not null) user.Children.Add(Muted("📎 " + Path.GetFileName(_attachment)));
        if (text != "") user.Children.Add(Text(text));

        // Forward slashes: models treat "\_" and friends as markdown escapes and drop the backslash.
        _history.Add(new ChatMessage(ChatRole.User,
            _attachment is null ? text : $"{text}\n\n[Attached photo: {_attachment.Replace('\\', '/')}]".Trim()));
        Input.Text = "";
        OnClearAttachment(null, e);

        var reply = AddBubble(user: false);
        var thinking = Muted("Thinking…");
        reply.Children.Add(thinking);
        SendButton.IsEnabled = false;
        try
        {
            var tools = _tools.Select(t => (AITool)new ScreenTool(t, _mcp,
                call => Dispatcher.UIThread.Post(() => { reply.Children.Insert(reply.Children.Count - 1, Muted("🔧 " + call)); ScrollToEnd(); }),
                image => Dispatcher.UIThread.Post(() => { reply.Children.Insert(reply.Children.Count - 1, Picture(image)); ScrollToEnd(); })))
                .ToList();
            var response = await _chat.GetResponseAsync(_history, new ChatOptions { Tools = tools });
            _history.AddRange(response.Messages);
            reply.Children.Remove(thinking);
            reply.Children.Add(Text(response.Text));
        }
        catch (Exception ex)
        {
            reply.Children.Remove(thinking);
            reply.Children.Add(Text("Something went wrong: " + ex.Message));
        }
        finally
        {
            SendButton.IsEnabled = true;
            ScrollToEnd();
            Input.Focus();
        }
    }

    private async void OnAttach(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a wildlife photo",
            FileTypeFilter = [new FilePickerFileType("Photos") { Patterns = ["*.jpg", "*.jpeg", "*.png"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Attach(path);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } path) Attach(path);
    }

    private void OnClearAttachment(object? sender, RoutedEventArgs e)
    {
        _attachment = null;
        Chip.IsVisible = false;
    }

    private void Attach(string path)
    {
        if (!PhotoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())) return;

        // When SpeciesNet runs in Docker it can only read PHOTOS_DIR, so copy photos from elsewhere into it.
        // ponytail: copies are never cleaned up; add a sweep if the folder grows.
        if (_hostRoot is not null && !Path.GetFullPath(path).StartsWith(_hostRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var uploads = Path.Combine(_hostRoot, "chat-uploads");
            Directory.CreateDirectory(uploads);
            var copy = Path.Combine(uploads, $"{Guid.NewGuid():N}{Path.GetExtension(path).ToLowerInvariant()}");
            File.Copy(path, copy);
            ChipText.Text = Path.GetFileName(path);
            path = copy;
        }
        else
        {
            ChipText.Text = Path.GetFileName(path);
        }
        _attachment = path;
        Chip.IsVisible = true;
        Input.Focus();
    }

    private StackPanel AddBubble(bool user)
    {
        var content = new StackPanel { Spacing = 6 };
        var bubble = new Border { Child = content };
        bubble.Classes.Add(user ? "user" : "bot");
        Messages.Children.Add(bubble);
        ScrollToEnd();
        return content;
    }

    private static SelectableTextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Muted(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };

    private static Image Picture(byte[] jpeg) =>
        new() { Source = new Bitmap(new MemoryStream(jpeg)), MaxHeight = 420, Stretch = Stretch.Uniform };

    private void ScrollToEnd() => Dispatcher.UIThread.Post(Scroll.ScrollToEnd, DispatcherPriority.Background);

    // The sample lives in this repo, so find the server project by walking up from the build output.
    private static string FindServerProject()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var project = Path.Combine(dir.FullName, "src", "SpeciesNetMcp", "SpeciesNetMcp.csproj");
            if (File.Exists(project)) return project;
        }
        throw new FileNotFoundException("Cannot find src/SpeciesNetMcp/SpeciesNetMcp.csproj above " + AppContext.BaseDirectory);
    }
}

/// <summary>
/// Wraps an MCP tool so the model only gets the text result; the photo with boxes goes to the window.
/// As base64 it would cost the model ~100k tokens per photo.
/// </summary>
internal sealed class ScreenTool(McpClientTool tool, McpClient mcp, Action<string> onCall, Action<byte[]> onImage)
    : DelegatingAIFunction(tool)
{
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken ct)
    {
        onCall($"{Name}({string.Join(", ", arguments.Select(a => $"{a.Key}: {a.Value}"))})");
        var result = await mcp.CallToolAsync(Name, arguments, cancellationToken: ct);
        foreach (var image in result.Content.OfType<ImageContentBlock>()) onImage(image.DecodedData.ToArray());

        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        return result.IsError == true ? "Tool error: " + text : text;
    }
}
