using System.ClientModel;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using OpenAI;
using SpeciesNetMcp.Chat;
using SpeciesNetMcp.Chat.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// LLM: any OpenAI-compatible endpoint (OpenAI, Azure OpenAI, Ollama, LM Studio, Gemini, ...).
// The model reads the MCP tools' descriptions and decides which one to call.
var chat = builder.Configuration.GetSection("Chat");
var endpoint = chat["Endpoint"];
var apiKey = chat["ApiKey"] is { Length: > 0 } key ? key
    : Environment.GetEnvironmentVariable("OPENAI_API_KEY") is { Length: > 0 } envKey ? envKey
    : !string.IsNullOrEmpty(endpoint) ? "unused" // local servers such as Ollama take no key
    : throw new InvalidOperationException("Set Chat:ApiKey (dotnet user-secrets set Chat:ApiKey <key>) or OPENAI_API_KEY.");
var openAi = new OpenAIClientOptions();
if (!string.IsNullOrEmpty(endpoint)) openAi.Endpoint = new Uri(endpoint);

builder.Services
    .AddChatClient(new OpenAI.Chat.ChatClient(chat["Model"], new ApiKeyCredential(apiKey), openAi).AsIChatClient())
    .UseFunctionInvocation();

// MCP: start the server as a child process and talk to it over stdio. It inherits this process's
// environment; HostRoot is passed explicitly too, in case it was only set in appsettings.json.
var hostRoot = builder.Configuration["SpeciesNet:HostRoot"];
var mcp = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "SpeciesNetMcp",
    Command = "dotnet",
    Arguments = ["run", "--project", FindServerProject()],
    EnvironmentVariables = string.IsNullOrEmpty(hostRoot) ? null : new Dictionary<string, string?> { ["SpeciesNet__HostRoot"] = hostRoot },
}));
builder.Services.AddSingleton(mcp);
builder.Services.AddSingleton(new ChatSettings(
    await mcp.ListToolsAsync(),
    // Uploaded photos must land where SpeciesNet can read them: inside PHOTOS_DIR when it runs in Docker.
    Path.GetFullPath(Path.Combine(string.IsNullOrEmpty(hostRoot) ? Path.GetTempPath() : hostRoot, "chat-uploads"))));

var app = builder.Build();
app.Lifetime.ApplicationStopping.Register(() => mcp.DisposeAsync().AsTask().Wait());

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();

// The sample lives in this repo, so find the server project by walking up from the build output.
static string FindServerProject()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        var project = Path.Combine(dir.FullName, "src", "SpeciesNetMcp", "SpeciesNetMcp.csproj");
        if (File.Exists(project)) return project;
    }
    throw new FileNotFoundException("Cannot find src/SpeciesNetMcp/SpeciesNetMcp.csproj above " + AppContext.BaseDirectory);
}
