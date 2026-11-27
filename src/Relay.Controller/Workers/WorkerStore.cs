using System.Text.Json;
using Microsoft.Data.Sqlite;
using Relay.Contracts.Workers;
using Relay.Controller.Events;
using Relay.Controller.Persistence;
using Relay.Controller.Security;

namespace Relay.Controller.Workers;

public sealed partial class WorkerStore(RelayDatabase database, TimeProvider clock)
{
    internal WorkerRegistration? Register(WorkerEnrollment enrollment, WorkerRegistrationRequest request, int lifetimeSeconds)
    {
        using var connection = database.OpenReady();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = clock.GetUtcNow();
        var capacity = request.LeaseCapacity ?? enrollment.LeaseCapacity;
        using (var active = new SqliteCommand("""
            SELECT count(*) FROM relay_leases
            WHERE worker_id = $worker AND finished_at IS NULL AND expires_at > $now;
            """, connection, transaction))
        {
            active.Parameters.AddWithValue("$worker", enrollment.WorkerId);
            active.Parameters.AddWithValue("$now", now.UtcTicks);
            if ((long)active.ExecuteScalar()! > capacity) throw new CapacityBelowActiveException();
        }
        var expires = now.AddSeconds(lifetimeSeconds);
        var token = BearerCredentials.IssueWorkerToken();
        var tokenHash = BearerCredentials.Digest(token);
        var capabilities = JsonSerializer.Serialize(request.Capabilities);

        using var machine = new SqliteCommand("""
            INSERT INTO relay_machines (machine_id) VALUES ($machine)
            ON CONFLICT (machine_id) DO NOTHING;
            """, connection, transaction);
        machine.Parameters.AddWithValue("$machine", enrollment.MachineId);
        var firstMachine = machine.ExecuteNonQuery() == 1;

        using var create = new SqliteCommand("""
            INSERT INTO relay_workers (
                worker_id, machine_id, agent_id, role, runtime, capabilities_json,
                state, token_hash, token_expires_at, last_seen_at)
            VALUES ($worker, $machine, $agent, $role, $runtime, $capabilities,
                    'online', $hash, $expires, $seen)
            ON CONFLICT DO NOTHING
            RETURNING state;
            """, connection, transaction);
        BindRegistration(create);

        var state = create.ExecuteScalar() as string;
        var metadataChanged = state is not null;
        if (state is null)
        {
            using (var previous = new SqliteCommand("""
                SELECT role, runtime, capabilities_json,
                    coalesce((SELECT lease_capacity FROM relay_worker_capacity WHERE worker_id = $worker), 1)
                FROM relay_workers WHERE worker_id = $worker;
                """, connection, transaction))
            {
                previous.Parameters.AddWithValue("$worker", enrollment.WorkerId);
                using var reader = previous.ExecuteReader();
                metadataChanged = reader.Read() &&
                    (reader.GetString(0) != request.Role || reader.GetString(1) != request.Runtime ||
                     reader.GetInt32(3) != capacity || !new HashSet<string>(
                         JsonSerializer.Deserialize<string[]>(reader.GetString(2))!, StringComparer.Ordinal)
                         .SetEquals(request.Capabilities));
            }

            using var rotate = new SqliteCommand("""
                UPDATE relay_workers
                SET role = $role, runtime = $runtime, capabilities_json = $capabilities,
                    token_hash = $hash, token_expires_at = $expires, last_seen_at = $seen
                WHERE worker_id = $worker AND machine_id = $machine AND agent_id = $agent
                RETURNING state;
                """, connection, transaction);
            BindRegistration(rotate);
            state = rotate.ExecuteScalar() as string;
        }

        if (state is null)
        {
            return null;
        }

        using (var saveCapacity = new SqliteCommand("""
            INSERT INTO relay_worker_capacity (worker_id, lease_capacity) VALUES ($worker, $capacity)
            ON CONFLICT (worker_id) DO UPDATE SET lease_capacity = excluded.lease_capacity;
            """, connection, transaction))
        {
            saveCapacity.Parameters.AddWithValue("$worker", enrollment.WorkerId);
            saveCapacity.Parameters.AddWithValue("$capacity", capacity);
            saveCapacity.ExecuteNonQuery();
        }

        if (firstMachine)
        {
            EventJournal.Append(transaction, "MachineRegistered", now,
                new { name = enrollment.MachineId, capabilities = request.Capabilities }, machineId: enrollment.MachineId);
        }

        if (metadataChanged)
        {
            EventJournal.Append(transaction, "AgentRegistered", now,
                new { role = request.Role, runtime = request.Runtime, capabilities = request.Capabilities, leaseCapacity = capacity },
                machineId: enrollment.MachineId, agentId: enrollment.AgentId);
        }

        WorkerState.JournalChange(transaction,
            new WorkerIdentity(enrollment.WorkerId, enrollment.MachineId, enrollment.AgentId, request.Capabilities, state), state, now);
        transaction.Commit();
        return new WorkerRegistration(enrollment.WorkerId, enrollment.MachineId, enrollment.AgentId,
            request.Capabilities, state, token, expires.UtcDateTime) { LeaseCapacity = capacity };

        void BindRegistration(SqliteCommand command)
        {
            command.Parameters.AddWithValue("$worker", enrollment.WorkerId);
            command.Parameters.AddWithValue("$machine", enrollment.MachineId);
            command.Parameters.AddWithValue("$agent", enrollment.AgentId);
            command.Parameters.AddWithValue("$role", request.Role);
            command.Parameters.AddWithValue("$runtime", request.Runtime);
            command.Parameters.AddWithValue("$capabilities", capabilities);
            command.Parameters.AddWithValue("$hash", tokenHash);
            command.Parameters.AddWithValue("$expires", expires.UtcTicks);
            command.Parameters.AddWithValue("$seen", now.UtcTicks);
        }
    }

    public WorkerAuthentication Authenticate(HttpRequest request, string routeWorkerId)
    {
        var bearer = BearerCredentials.Read(request);
        if (bearer is null || !BearerCredentials.IsWorkerToken(bearer))
        {
            return new(null, "unauthorized");
        }

        using var connection = database.OpenReady();
        return Authenticate(connection, transaction: null, bearer, routeWorkerId, clock.GetUtcNow());
    }

    // Future mutation endpoints can authenticate against the same transaction used to authorize the change.
    public static WorkerAuthentication Authenticate(
        SqliteConnection connection, SqliteTransaction? transaction, string bearer,
        string? routeWorkerId, DateTimeOffset now)
    {
        if (!BearerCredentials.IsWorkerToken(bearer))
        {
            return new(null, "unauthorized");
        }

        using var command = new SqliteCommand("""
            SELECT worker_id, machine_id, agent_id, capabilities_json, state, last_seen_at,
                coalesce((SELECT lease_capacity FROM relay_worker_capacity c WHERE c.worker_id = relay_workers.worker_id), 1)
            FROM relay_workers
            WHERE token_hash = $hash AND token_expires_at > $now;
            """, connection, transaction);
        command.Parameters.AddWithValue("$hash", BearerCredentials.Digest(bearer));
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return new(null, "unauthorized");
        }

        var workerId = reader.GetString(0);
        if (routeWorkerId is not null && !string.Equals(workerId, routeWorkerId, StringComparison.Ordinal))
        {
            return new(null, "worker-mismatch");
        }

        return new(new WorkerIdentity(workerId, reader.GetString(1), reader.GetString(2),
            JsonSerializer.Deserialize<string[]>(reader.GetString(3))!, reader.GetString(4))
            { LastSeenTicks = reader.GetInt64(5), LeaseCapacity = reader.GetInt32(6) }, null);
    }
}

public sealed record WorkerIdentity(string WorkerId, string MachineId, string AgentId, string[] Capabilities, string State)
{
    internal int LeaseCapacity { get; init; } = 1;
    internal long LastSeenTicks { get; init; }
}
public readonly record struct WorkerAuthentication(WorkerIdentity? Identity, string? ErrorCode);

internal sealed class CapacityBelowActiveException : Exception { }
