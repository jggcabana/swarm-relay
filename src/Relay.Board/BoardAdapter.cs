using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Relay.Contracts.Events;
using Relay.Contracts.Leases;
using Relay.Contracts.Tasks;

namespace Relay.Board;

public sealed record ImportReceipt(TaskManifest Manifest, bool Confirmed);
public sealed record AdapterState(string StreamId, long After, Dictionary<string, ImportReceipt> Imports);

// One adapter process owns this board and checkpoint. Item writes precede cursor writes:
// interruption can replay a projection, but cannot skip an unwritten result.
public sealed class BoardAdapter(HttpClient client, IBoard board, string checkpoint, string operatorBearer)
{
    public async Task<int> RunOnceAsync(CancellationToken cancellation = default)
    {
        var state = File.Exists(checkpoint)
            ? JsonSerializer.Deserialize<AdapterState>(await File.ReadAllTextAsync(checkpoint, cancellation), FileBoard.Json)
                ?? throw new InvalidDataException("Missing adapter state.")
            : null;
        var page = await GetPage(state?.After ?? 0, cancellation);
        if (state is null || state.StreamId != page.StreamId)
        {
            // Receipts belong to a stream. A replacement relay cannot inherit ownership.
            state = new(page.StreamId, 0, []);
            await Save(state, cancellation);
        }
        var items = (await board.ReadAsync(cancellation)).ToDictionary(item => item.Id, StringComparer.Ordinal);
        var imported = 0;
        foreach (var item in items.Values)
        {
            if (!state.Imports.TryGetValue(item.Id, out var receipt))
            {
                if (item.State != BoardState.Ready) continue;
                if (state.Imports.Values.Any(other => other.Manifest.TaskId == item.Manifest.TaskId))
                    throw new InvalidDataException("Board items must identify distinct relay tasks.");
                receipt = new(item.Manifest with { BoardRef = item.Id }, false);
                state.Imports.Add(item.Id, receipt);
                await Save(state, cancellation); // Pin the request before a possibly ambiguous HTTP outcome.
            }
            if (receipt.Confirmed) continue;
            using var request = Request(HttpMethod.Post, "/tasks");
            request.Headers.Add("Idempotency-Key", item.Id);
            request.Content = JsonContent.Create(receipt.Manifest);
            using var response = await client.SendAsync(request, cancellation);
            response.EnsureSuccessStatusCode();
            state.Imports[item.Id] = receipt with { Confirmed = true };
            await Save(state, cancellation);
            imported++;
        }
        var cursor = new EventCursor(state.StreamId, state.After);
        while (true)
        {
            page = await GetPage(state.After, cancellation);
            if (page.StreamId != state.StreamId)
                throw new InvalidOperationException("Relay stream changed during synchronization; run again.");
            foreach (var entry in page.Events)
            {
                var classification = cursor.Observe(entry);
                if (classification is not ("accept" or "skip-unknown-event"))
                    throw new InvalidDataException("Event stream diagnostic: " + classification);
                if (classification == "accept" && entry.TryGetProperty("taskId", out var taskId))
                {
                    var owner = state.Imports.SingleOrDefault(pair => pair.Value.Confirmed
                        && pair.Value.Manifest.TaskId == taskId.GetString());
                    if (owner.Key is not null && items.TryGetValue(owner.Key, out var item))
                    {
                        var projected = Project(item, entry);
                        if (projected != item)
                        {
                            await board.WriteAsync(projected, cancellation);
                            items[owner.Key] = projected;
                        }
                    }
                }
                state = state with { After = cursor.LastSequence };
                await Save(state, cancellation);
            }
            if (page.NextAfter != state.After) throw new InvalidDataException("Invalid page watermark.");
            if (page.Events.Length == 0) return imported;
        }
    }

    private static BoardItem Project(BoardItem item, JsonElement entry)
    {
        var type = entry.GetProperty("eventType").GetString();
        var payload = entry.GetProperty("payload");
        var attempt = entry.TryGetProperty("attemptId", out var id) ? id.GetString() : item.AttemptId;
        return type switch
        {
            "TaskAssigned" => item with { State = BoardState.InProgress, AttemptId = attempt,
                HeadCommit = null, Verification = [] },
            "TaskCompleted" or "TaskFailed" => item with
            {
                State = type == "TaskCompleted" ? BoardState.Done : BoardState.Failed,
                AttemptId = attempt,
                HeadCommit = payload.TryGetProperty("headCommit", out var head) ? head.GetString() : null,
                Verification = payload.TryGetProperty("verification", out var legs)
                    ? legs.Deserialize<VerificationLeg[]>(FileBoard.Json) ?? [] : []
            },
            _ => item
        };
    }

    private async Task<EventPage> GetPage(long after, CancellationToken cancellation)
    {
        using var request = Request(HttpMethod.Get, $"/events?after={after}&limit=1000");
        using var response = await client.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EventPage>(cancellation)
            ?? throw new InvalidDataException("Missing event page.");
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorBearer);
        return request;
    }

    private Task Save(AdapterState state, CancellationToken cancellation) =>
        FileBoard.AtomicWriteAsync(checkpoint, state, cancellation);
}
