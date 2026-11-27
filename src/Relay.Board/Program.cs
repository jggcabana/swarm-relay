using Relay.Board;
using System.Text.Json;

if (args.Length is < 1 or > 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var endpoint)
    || endpoint.Scheme != "http" || !endpoint.IsLoopback || !string.IsNullOrEmpty(endpoint.UserInfo))
{
    Console.Error.WriteLine("Usage: Relay.Board http://localhost:PORT [board-directory]");
    return 2;
}
var bearer = Environment.GetEnvironmentVariable("RELAY_BOARD_OPERATOR_BEARER");
if (string.IsNullOrWhiteSpace(bearer))
{
    Console.Error.WriteLine("Configure RELAY_BOARD_OPERATOR_BEARER for the local operator.");
    return 2;
}
var directory = Path.GetFullPath(args.Length == 2 ? args[1] : "demo/board");
using var client = new HttpClient { BaseAddress = endpoint };
try
{
    var adapter = new BoardAdapter(client, new FileBoard(Path.Combine(directory, "items")),
        Path.Combine(directory, "adapter-state.json"), bearer);
    Console.WriteLine($"Imported {await adapter.RunOnceAsync()} item(s).");
    return 0;
}
catch (Exception error) when (error is HttpRequestException or IOException or JsonException
    or InvalidOperationException or ArgumentException or OperationCanceledException)
{
    Console.Error.WriteLine("Board synchronization failed; checkpoint retained for retry.");
    return 1;
}
