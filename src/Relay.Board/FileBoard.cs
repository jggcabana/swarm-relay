using System.Text.Json;
using System.Text.Json.Serialization;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;

namespace Relay.Board;

public enum BoardState { New, Ready, InProgress, Done, Failed }
public sealed record BoardItem(string Id, BoardState State, TaskManifest Manifest)
{
    public string? HeadCommit { get; init; }
    public VerificationLeg[] Verification { get; init; } = [];
    public string? AttemptId { get; init; }
}

public interface IBoard
{
    Task<BoardItem[]> ReadAsync(CancellationToken cancellation = default);
    Task WriteAsync(BoardItem item, CancellationToken cancellation = default);
}

public sealed class FileBoard(string directory) : IBoard
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<BoardState>() }
    };

    public async Task<BoardItem[]> ReadAsync(CancellationToken cancellation = default)
    {
        var items = new List<BoardItem>();
        foreach (var path in Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var item = JsonSerializer.Deserialize<BoardItem>(await File.ReadAllTextAsync(path, cancellation), Json)
                ?? throw new InvalidDataException("Missing board item.");
            if (Path.GetFileNameWithoutExtension(path) != item.Id || !ValidId(item.Id)
                || !Enum.IsDefined(item.State) || items.Any(previous => previous.Id == item.Id))
                throw new InvalidDataException("Board ids must be unique safe filenames matching their items.");
            items.Add(item);
        }
        return items.ToArray();
    }

    public Task WriteAsync(BoardItem item, CancellationToken cancellation = default)
    {
        if (!ValidId(item.Id)) throw new InvalidDataException("Invalid board id.");
        return AtomicWriteAsync(Path.Combine(directory, item.Id + ".json"), item, cancellation);
    }

    private static bool ValidId(string id) => id.Length is > 0 and <= 128
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    internal static async Task AtomicWriteAsync<T>(string path, T value, CancellationToken cancellation)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value, Json), cancellation);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
