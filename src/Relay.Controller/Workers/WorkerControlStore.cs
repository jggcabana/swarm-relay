using Microsoft.Data.Sqlite;
using Relay.Contracts.Workers;
using Relay.Controller.Events;

namespace Relay.Controller.Workers;

public sealed partial class WorkerStore
{
    internal WorkerControl? Control(string workerId, string action, string operatorId, TimeSpan freshness)
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = clock.GetUtcNow();
        WorkerIdentity worker;
        using (var find = new SqliteCommand("""
            SELECT machine_id, agent_id, state, last_seen_at FROM relay_workers WHERE worker_id = $worker;
            """, connection, transaction))
        {
            find.Parameters.AddWithValue("$worker", workerId);
            using var reader = find.ExecuteReader();
            if (!reader.Read()) return null;
            worker = new(workerId, reader.GetString(0), reader.GetString(1), [], reader.GetString(2))
                { LastSeenTicks = reader.GetInt64(3) };
        }
        var gate = WorkerState.Gate(transaction, worker, action: action);
        EventJournal.Append(transaction, "ControlIssued", now, new { action, operatorId },
            machineId: worker.MachineId, agentId: worker.AgentId);
        WorkerState.SaveGate(transaction, worker, gate);
        var effective = WorkerState.Effective(worker with { State = gate }, now, freshness);
        WorkerState.JournalChange(transaction, worker, effective, now);
        transaction.Commit();
        return new(workerId, effective);
    }
}
