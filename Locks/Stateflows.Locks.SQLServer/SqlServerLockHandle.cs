using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Interfaces;

namespace Stateflows.Locks.SQLServer
{
    internal sealed class SqlServerLockHandle : IStateflowsLockHandle
    {
        private readonly string resource;
        private readonly SqlConnection connection;
        private readonly IDisposable lease;
        private readonly ILogger logger;
        private readonly CancellationTokenSource lost = new();
        private readonly CancellationTokenSource stop = new();
        private readonly TaskCompletionSource<Task> lossCancellation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task monitor;
        private readonly object sync = new();
        private Task? disposal;
        private int state;

        public SqlServerLockHandle(BehaviorId id, string resource, SqlConnection connection, IDisposable lease, ILogger logger)
        {
            BehaviorId = id;
            this.resource = resource;
            this.connection = connection;
            this.lease = lease;
            this.logger = logger;
            connection.StateChange += OnStateChange;
            monitor = MonitorAsync();
        }

        public BehaviorId BehaviorId { get; }
        public CancellationToken LockLost => lost.Token;

        private void OnStateChange(object sender, StateChangeEventArgs args)
        {
            if (args.OriginalState == ConnectionState.Open && args.CurrentState != ConnectionState.Open)
                SignalLost(null);
        }

        private async Task MonitorAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stop.Token).ConfigureAwait(false);
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT APPLOCK_MODE(N'public', @resource, N'Session')";
                    command.CommandTimeout = 5;
                    command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
                    var mode = await command.ExecuteScalarAsync().ConfigureAwait(false);
                    if (!string.Equals(mode as string, "Exclusive", StringComparison.Ordinal))
                    {
                        SignalLost(new InvalidOperationException($"SQL Server reported lock mode '{mode}' instead of Exclusive."));
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                if (Volatile.Read(ref state) == 2)
                {
                    logger.LogError(exception, "SQL Server lock monitoring failed during disposal for {BehaviorId}.", BehaviorId);
                    throw;
                }
                SignalLost(exception);
            }
        }

        private void SignalLost(Exception? exception)
        {
            if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
                return;
            try
            {
                logger.LogError(exception, "SQL Server lock was lost for {BehaviorId}.", BehaviorId);
                lossCancellation.TrySetResult(lost.CancelAsync());
            }
            catch (Exception signalException)
            {
                lossCancellation.TrySetException(signalException);
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            lock (sync)
                return new ValueTask(disposal ??= DisposeCoreAsync());
        }

        private async Task DisposeCoreAsync()
        {
            var wasLost = Interlocked.CompareExchange(ref state, 2, 0) == 1;
            if (wasLost)
                Interlocked.CompareExchange(ref state, 3, 1);
            stop.Cancel();
            Task? cancellation = null;
            try
            {
                if (wasLost)
                    cancellation = await lossCancellation.Task.ConfigureAwait(false);
                await monitor.ConfigureAwait(false);
                if (connection.State == ConnectionState.Open)
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        DECLARE @result int;
                        EXEC @result = sys.sp_releaseapplock @Resource = @resource,
                            @LockOwner = 'Session', @DbPrincipal = 'public';
                        SELECT @result;
                        """;
                    command.CommandTimeout = 5;
                    command.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
                    var result = (int)(await command.ExecuteScalarAsync().ConfigureAwait(false))!;
                    if (result < 0)
                        throw new InvalidOperationException($"SQL Server application lock release failed with result {result}.");
                }
            }
            finally
            {
                connection.StateChange -= OnStateChange;
                try
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    lease.Dispose();
                    stop.Dispose();
                    if (cancellation == null)
                        lost.Dispose();
                    else
                        _ = FinishCancellationAsync(cancellation);
                }
            }
        }

        private async Task FinishCancellationAsync(Task cancellation)
        {
            try
            {
                await cancellation.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "A lock-loss cancellation callback failed for {BehaviorId}.", BehaviorId);
            }
            finally
            {
                lost.Dispose();
            }
        }
    }
}
