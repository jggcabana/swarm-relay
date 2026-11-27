using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Leases;
using Relay.Contracts.Workers;
using Relay.Controller.Events;
using Relay.Controller.Workers;

namespace Relay.Controller.Leases;

internal sealed partial class LeaseStore
{
    internal LeaseMutation<WorkerHeartbeat> Heartbeat(string bearer, string workerId, LeaseProof[] proofs, bool plural,
        WorkerTelemetry telemetry, TimeSpan usageFreshness, TimeSpan stallAfter) =>
        Mutate(bearer, workerId, (transaction, worker, now) =>
        {
            var diagnostics = new List<string>(telemetry.Diagnostics);
            var usage = telemetry.Usage;
            if (usage is { } sample)
            {
                var previous = WorkerState.Latest(transaction, worker, "UsageReported");
                if (sample.GetProperty("intervalEnd").GetDateTime() > now.UtcDateTime
                    || previous is { } last && sample.GetProperty("intervalStart").GetDateTime()
                        < last.GetProperty("payload").GetProperty("intervalEnd").GetDateTime())
                {
                    diagnostics.Add("invalid-usage-telemetry");
                    usage = null;
                }
            }

            var exhausted = telemetry.Exhausted ?? WorkerState.Exhausted(transaction, worker);
            var gate = WorkerState.Gate(transaction, worker, exhausted);
            WorkerState.SaveGate(transaction, worker, gate);
            using (var touch = new SqliteCommand("UPDATE relay_workers SET last_seen_at = $now WHERE worker_id = $worker;",
                transaction.Connection, transaction))
            {
                touch.Parameters.AddWithValue("$now", now.UtcTicks);
                touch.Parameters.AddWithValue("$worker", worker.WorkerId);
                touch.ExecuteNonQuery();
            }

            var renewed = new List<RenewedLease>();
            var rejected = new List<LeaseDiagnostic>();
            foreach (var proof in proofs)
            {
                var result = TryRenew(transaction, worker.WorkerId, proof, now, timing.Lifetime);
                if (result is not null) renewed.Add(result);
                else rejected.Add(new("stale-attempt", proof.LeaseId));
            }
            var renewal = plural ? null : renewed.SingleOrDefault();
            if (rejected.Count > 0) diagnostics.Add("stale-attempt");
            var payload = new Dictionary<string, object?> { ["simulated"] = false, ["exhausted"] = exhausted };
            if (telemetry.Resources is { } resources)
                foreach (var field in resources.EnumerateObject()) payload[field.Name] = field.Value;
            if (telemetry.Load is { } load) payload["load"] = load;
            if (plural) payload["renewals"] = renewed.Select(r => new
                { r.Response.LeaseId, r.TaskId, r.AttemptId, r.Response.ExpiresAt }).ToArray();
            else if (renewal is not null) payload["renewal"] = renewal.Response;
            EventJournal.Append(transaction, "HeartbeatReceived", now, payload,
                machineId: worker.MachineId, agentId: worker.AgentId, taskId: renewal?.TaskId,
                attemptId: renewal?.AttemptId, correlationId: renewal?.CorrelationId);
            if (usage is { } accepted)
                EventJournal.Append(transaction, "UsageReported", now, (object)accepted,
                    machineId: worker.MachineId, agentId: worker.AgentId);
            WorkerState.JournalChange(transaction, worker, gate, now);
            return new WorkerHeartbeat(now.UtcDateTime, gate, renewal?.Response, diagnostics.ToArray())
            {
                Renewals = plural ? renewed.Select(r => r.Response).ToArray() : null,
                LeaseDiagnostics = plural ? rejected.ToArray() : null,
                Usage = WorkerState.Usage(transaction, worker, now, usageFreshness),
                ProgressState = WorkerState.Progress(transaction, worker, now, stallAfter)
            };
        });
}
