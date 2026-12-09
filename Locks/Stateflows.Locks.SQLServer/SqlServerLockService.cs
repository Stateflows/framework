using System;
using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Lock;

namespace Stateflows.Locks.SQLServer
{
    internal sealed class SqlServerLockService(
        Func<Task<string>> connectionStringFactory,
        LocalLockGate localGate,
        ITenantAccessor tenantAccessor,
        IStateflowsTenantProvider tenantProvider,
        ILogger<SqlServerLockHandle> logger) : IStateflowsLock
    {
        public Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, TimeSpan? timeout = null)
            => AquireLockAsync(id, string.Empty, timeout);

        public async Task<IStateflowsLockHandle> AquireLockAsync(BehaviorId id, string scope, TimeSpan? timeout = null)
        {
            ArgumentNullException.ThrowIfNull(scope);
            var wait = timeout ?? Timeout.InfiniteTimeSpan;
            if (wait != Timeout.InfiniteTimeSpan && (wait < TimeSpan.Zero || wait.TotalMilliseconds > int.MaxValue))
                throw new ArgumentOutOfRangeException(nameof(timeout));

            var tenant = tenantAccessor.CurrentTenantId;
            if (string.IsNullOrWhiteSpace(tenant) ||
                !string.Equals(tenant, tenantProvider.GetCurrentTenantId(), StringComparison.Ordinal))
                throw new InvalidOperationException("The SQL lock tenant does not match the ambient tenant.");

            var identity = JsonSerializer.Serialize(new[] { tenant, id.Type, id.Name, id.Instance, scope });
            var resource = "Stateflows:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            var started = Stopwatch.GetTimestamp();
            var lease = await localGate.AcquireAsync((tenant, resource), wait).ConfigureAwait(false);
            SqlConnection? connection = null;
            try
            {
                var factoryTask = connectionStringFactory();
                string connectionString;
                try
                {
                    connectionString = wait == Timeout.InfiniteTimeSpan
                        ? await factoryTask.ConfigureAwait(false)
                        : await factoryTask.WaitAsync(Remaining(wait, started)).ConfigureAwait(false);
                }
                catch (TimeoutException) when (!factoryTask.IsCompleted)
                {
                    _ = ObserveTimedOutFactoryAsync(factoryTask);
                    throw;
                }
                ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
                if (!string.Equals(tenant, tenantProvider.GetCurrentTenantId(), StringComparison.Ordinal) ||
                    !string.Equals(tenant, tenantAccessor.CurrentTenantId, StringComparison.Ordinal))
                    throw new InvalidOperationException("The SQL lock connection factory changed the tenant.");

                var settings = new SqlConnectionStringBuilder(connectionString)
                {
                    Pooling = false,
                    ConnectRetryCount = 0,
                    Enlist = false
                };
                connection = new SqlConnection(settings.ConnectionString);
                var remaining = Remaining(wait, started);
                if (wait != TimeSpan.Zero && wait != Timeout.InfiniteTimeSpan && remaining == TimeSpan.Zero)
                    throw new TimeoutException("Timed out before opening the SQL Server lock connection.");
                using var openTimeout = remaining > TimeSpan.Zero && remaining != Timeout.InfiniteTimeSpan
                    ? new CancellationTokenSource(remaining)
                    : null;
                try
                {
                    await connection.OpenAsync(openTimeout?.Token ?? CancellationToken.None).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (openTimeout?.IsCancellationRequested == true)
                {
                    throw new TimeoutException("Timed out opening the SQL Server lock connection.");
                }

                remaining = Remaining(wait, started);
                if (wait != TimeSpan.Zero && wait != Timeout.InfiniteTimeSpan && remaining == TimeSpan.Zero)
                    throw new TimeoutException("Timed out before acquiring the SQL Server application lock.");
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive',
                        @LockOwner = 'Session', @LockTimeout = @timeout, @DbPrincipal = 'public';
                    SELECT @result;
                    """;
                command.CommandTimeout = remaining == Timeout.InfiniteTimeSpan
                    ? 0
                    : (int)Math.Ceiling(remaining.TotalSeconds) + 5;
                command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
                command.Parameters.Add("@timeout", SqlDbType.Int).Value = remaining == Timeout.InfiniteTimeSpan
                    ? -1
                    : (int)Math.Ceiling(remaining.TotalMilliseconds);
                var result = (int)(await command.ExecuteScalarAsync().ConfigureAwait(false))!;
                if (result == -1)
                    throw new TimeoutException("Timed out acquiring the SQL Server application lock.");
                if (result < 0)
                    throw new InvalidOperationException($"SQL Server application lock acquisition failed with result {result}.");

                return new SqlServerLockHandle(id, resource, connection, lease, logger);
            }
            catch
            {
                try
                {
                    if (connection != null)
                        await connection.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    lease.Dispose();
                }
                throw;
            }
        }

        private static TimeSpan Remaining(TimeSpan timeout, long started)
        {
            if (timeout == Timeout.InfiniteTimeSpan)
                return timeout;
            var remaining = timeout - Stopwatch.GetElapsedTime(started);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        private async Task ObserveTimedOutFactoryAsync(Task<string> factoryTask)
        {
            try
            {
                await factoryTask.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "SQL Server lock connection factory failed after acquisition timed out.");
            }
        }
    }
}
