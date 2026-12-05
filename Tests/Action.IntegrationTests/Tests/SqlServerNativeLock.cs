using System.Data;
using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stateflows.Common;
using Stateflows.Common.Interfaces;
using Stateflows.StateMachines;

namespace Action.IntegrationTests.Tests;

[TestClass]
[TestCategory("SqlServer")]
public sealed class SqlServerNativeLock
{
    public sealed record Advance;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly string runId = Guid.NewGuid().ToString("N");
    private string connectionString = null!;
    private string applicationName = null!;
    private BehaviorId Id => new(BehaviorType.StateMachine, "native-sql-lock-test", runId);

    [TestInitialize]
    public async Task InitializeAsync()
    {
        applicationName = $"Stateflows.NativeLock.Tests.{runId}";
        var configured = Environment.GetEnvironmentVariable("STATEFLOWS_SQLSERVER");
        connectionString = new SqlConnectionStringBuilder(string.IsNullOrEmpty(configured)
            ? "Server=localhost;Database=Stateflows;Integrated Security=True;TrustServerCertificate=True;"
            : configured)
        {
            ApplicationName = applicationName,
            ConnectTimeout = 5,
            Pooling = false
        }.ConnectionString;

        await using var connection = new SqlConnection(connectionString);
        try { await connection.OpenAsync(); }
        catch (SqlException exception)
        {
            Assert.Inconclusive($"SQL Server test database is unavailable: {exception.Message}");
        }
    }

    private ServiceProvider CreateProvider(Func<IServiceProvider, Task<string>>? factory = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IStateflowsTenantProvider, TestTenantProvider>();
        services.AddStateflows(builder => builder.AddSqlServerLock(factory ?? (_ => Task.FromResult(connectionString))));
        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ITenantAccessor>().CurrentTenantId = provider.GetRequiredService<IStateflowsTenantProvider>().GetCurrentTenantId();
        return provider;
    }

    private sealed class TestTenantProvider : IStateflowsTenantProvider
    {
        public static readonly AsyncLocal<string?> Current = new();
        public string GetCurrentTenantId() => Current.Value ?? "host";
        public Task<IEnumerable<string>> GetAllTenantsAsync() =>
            Task.FromResult<IEnumerable<string>>(["host", "tenant-a", "tenant-b"]);
    }

    [TestCleanup]
    public void Cleanup() => TestTenantProvider.Current.Value = null;

    [TestMethod]
    [Timeout(60_000)]
    public async Task MonitoredLocksDisposePromptlyRepeatedly()
    {
        using var provider = CreateProvider();
        var locks = provider.GetRequiredService<IStateflowsLock>();
        for (var index = 0; index < 100; index++)
        {
            var handle = await locks.AquireLockAsync(Id, Timeout);
            Assert.IsTrue(handle.LockLost.CanBeCanceled);
            await handle.DisposeAsync().AsTask().WaitAsync(Timeout);
        }
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task LiveMonitoringPreservesLockUntilConcurrentDisposalCompletes()
    {
        using var provider = CreateProvider();
        using var contender = CreateProvider();
        var handle = await provider.GetRequiredService<IStateflowsLock>().AquireLockAsync(Id, Timeout);
        var lost = handle.LockLost;
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.IsFalse(handle.LockLost.IsCancellationRequested);
        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            contender.GetRequiredService<IStateflowsLock>().AquireLockAsync(Id, TimeSpan.FromMilliseconds(250)));
        await Task.WhenAll(handle.DisposeAsync().AsTask(), handle.DisposeAsync().AsTask()).WaitAsync(Timeout);
        Assert.IsFalse(lost.IsCancellationRequested, "Normal disposal must not report a lost lock.");
        await using var next = await contender.GetRequiredService<IStateflowsLock>().AquireLockAsync(Id, Timeout);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SameKeyWaitersDoNotOpenConnectionsBeforeLocalGate()
    {
        var calls = 0;
        using var provider = CreateProvider(_ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(connectionString);
        });
        var locks = provider.GetRequiredService<IStateflowsLock>();
        var first = await locks.AquireLockAsync(Id, Timeout);
        var followers = Enumerable.Range(0, 100).Select(async _ =>
        {
            await using var handle = await locks.AquireLockAsync(Id, Timeout);
        }).ToArray();
        try
        {
            Assert.AreEqual(1, Volatile.Read(ref calls));
            Assert.IsTrue(followers.All(task => !task.IsCompleted));
        }
        finally
        {
            await first.DisposeAsync();
            await Task.WhenAll(followers);
        }
        Assert.AreEqual(101, Volatile.Read(ref calls));
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task FactoryTimeoutReleasesLocalGate()
    {
        var firstFactory = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var provider = CreateProvider(_ =>
            Interlocked.Increment(ref calls) == 1 ? firstFactory.Task : Task.FromResult(connectionString));
        var locks = provider.GetRequiredService<IStateflowsLock>();
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => locks.AquireLockAsync(Id, TimeSpan.FromMilliseconds(250)));
        try
        {
            await using var handle = await locks.AquireLockAsync(Id, Timeout);
            Assert.AreEqual(2, calls);
        }
        finally { firstFactory.TrySetResult(connectionString); }
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task ConnectionFactoryCannotChangeTheLockTenant()
    {
        TestTenantProvider.Current.Value = "tenant-a";
        using var provider = CreateProvider(_ =>
        {
            TestTenantProvider.Current.Value = "tenant-b";
            return Task.FromResult(connectionString);
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            provider.GetRequiredService<IStateflowsLock>().AquireLockAsync(Id, Timeout));
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SeparateProvidersExcludeOneAnotherAndReleaseTheLock()
    {
        using var first = CreateProvider();
        using var second = CreateProvider();
        var firstLocks = first.GetRequiredService<IStateflowsLock>();
        var secondLocks = second.GetRequiredService<IStateflowsLock>();
        var handle = await firstLocks.AquireLockAsync(Id, Timeout);
        try
        {
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => secondLocks.AquireLockAsync(Id, TimeSpan.FromMilliseconds(300)));
        }
        finally { await handle.DisposeAsync(); }
        await using var next = await secondLocks.AquireLockAsync(Id, Timeout);
        Assert.IsFalse(next.LockLost.IsCancellationRequested);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SameDatabaseIsolatesTenantsAndDifferentScopes()
    {
        TestTenantProvider.Current.Value = "tenant-a";
        using var first = CreateProvider();
        TestTenantProvider.Current.Value = "tenant-b";
        using var second = CreateProvider();
        var a = first.GetRequiredService<IStateflowsLock>();
        var b = second.GetRequiredService<IStateflowsLock>();
        TestTenantProvider.Current.Value = "tenant-a";
        await using var aHandle = await a.AquireLockAsync(Id, Timeout);
        await using var scoped = await a.AquireLockAsync(Id, "other", Timeout);
        TestTenantProvider.Current.Value = "tenant-b";
        await using var bHandle = await b.AquireLockAsync(Id, Timeout);
        Assert.IsFalse(aHandle.LockLost.IsCancellationRequested);
        Assert.IsFalse(bHandle.LockLost.IsCancellationRequested);
    }

    [TestMethod]
    [Timeout(30_000)]
    public async Task TenantFactorySelectsTheExpectedDatabase()
    {
        var configuredSecond = Environment.GetEnvironmentVariable("STATEFLOWS_SQLSERVER_SECOND");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STATEFLOWS_SQLSERVER")) &&
            string.IsNullOrEmpty(configuredSecond))
            Assert.Inconclusive("Set STATEFLOWS_SQLSERVER_SECOND to a separate authorized test database.");
        var secondString = new SqlConnectionStringBuilder(configuredSecond ?? connectionString)
        {
            InitialCatalog = string.IsNullOrEmpty(configuredSecond) ? "Stateflows2" : new SqlConnectionStringBuilder(configuredSecond).InitialCatalog,
            ApplicationName = applicationName,
            Pooling = false
        }.ConnectionString;

        TestTenantProvider.Current.Value = "tenant-a";
        using var first = CreateProvider(_ => Task.FromResult(
            TestTenantProvider.Current.Value == "tenant-a" ? connectionString : secondString));
        TestTenantProvider.Current.Value = "tenant-b";
        using var second = CreateProvider(_ => Task.FromResult(
            TestTenantProvider.Current.Value == "tenant-a" ? connectionString : secondString));
        TestTenantProvider.Current.Value = "tenant-a";
        await using var a = await first.GetRequiredService<IStateflowsLock>().AquireLockAsync(Id, Timeout);
        TestTenantProvider.Current.Value = "tenant-b";
        await using var b = await second.GetRequiredService<IStateflowsLock>().AquireLockAsync(Id, Timeout);

        var controlString = new SqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = $"{applicationName}.control",
            Pooling = false
        }.ConnectionString;
        await using var control = new SqlConnection(controlString);
        await control.OpenAsync();
        using var command = control.CreateCommand();
        command.CommandText = "SELECT DB_NAME(database_id) FROM sys.dm_exec_sessions WHERE program_name = @name AND session_id <> @@SPID";
        command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = applicationName;
        var databases = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                databases.Add(reader.GetString(0));
        CollectionAssert.AreEquivalent(new[]
        {
            new SqlConnectionStringBuilder(connectionString).InitialCatalog,
            new SqlConnectionStringBuilder(secondString).InitialCatalog
        }, databases);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task KillingOnlyTheTestLockSessionSignalsLoss()
    {
        using var provider = CreateProvider();
        var locks = provider.GetRequiredService<IStateflowsLock>();
        await using var handle = await locks.AquireLockAsync(Id, Timeout);
        var lost = handle.LockLost;
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lost.Register(() =>
        {
            handle.DisposeAsync().AsTask().GetAwaiter().GetResult();
            disposal.TrySetResult();
        });
        await KillTestSessionAsync();
        await Task.Delay(Timeout, lost).ContinueWith(_ => { }, TaskScheduler.Default);
        Assert.IsTrue(lost.IsCancellationRequested, "The killed lock session must signal loss.");
        await disposal.Task.WaitAsync(Timeout);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SessionLossCancelsLegacyExecutionWithoutCommittingTransition()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; })
            .ConfigureServices(services =>
            services.AddStateflows(builder => builder.AddSqlServerLock(connectionString).AddLegacyRuntime()
                .AddStateMachines(machines => machines.AddStateMachine("sql-loss", machine => machine
                    .AddInitialState("active", state => state.AddTransition<Advance>("done", transition =>
                        transition.AddEffect(async context =>
                        {
                            using var registration = context.CancellationToken.Register(() => canceled.TrySetResult());
                            entered.TrySetResult();
                            await Task.WhenAny(canceled.Task, release.Task);
                            context.CancellationToken.ThrowIfCancellationRequested();
                        })))
                    .AddState("done"))))).Build();
        await host.StartAsync();
        try
        {
            using var scope = host.Services.CreateScope();
            Assert.IsTrue(scope.ServiceProvider.GetRequiredService<IStateMachineLocator>()
                .TryLocateStateMachine(new StateMachineId("sql-loss", runId), out var machine));
            using (machine)
            {
                Assert.AreEqual(EventStatus.Initialized, (await machine.SendAsync(new Initialize())).Status);
                var execution = machine.SendAsync(new Advance());
                try
                {
                    await entered.Task.WaitAsync(Timeout);
                    await KillTestSessionAsync();
                    await canceled.Task.WaitAsync(Timeout);
                    Assert.AreEqual(EventStatus.Failed, (await execution.WaitAsync(Timeout)).Status);
                    Assert.AreEqual("active", (await machine.GetStatusAsync()).Response.CurrentStates.Value);
                }
                finally
                {
                    release.TrySetResult();
                    await execution.WaitAsync(Timeout);
                }
            }
        }
        finally { await host.StopAsync(); }
    }

    private async Task KillTestSessionAsync()
    {
        var controlString = new SqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = $"{applicationName}.control",
            Pooling = false
        }.ConnectionString;
        await using var control = new SqlConnection(controlString);
        await control.OpenAsync();
        using var find = control.CreateCommand();
        find.CommandText = "SELECT session_id FROM sys.dm_exec_sessions WHERE program_name = @name AND session_id <> @@SPID";
        find.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = applicationName;
        var sessions = new List<int>();
        await using (var reader = await find.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                sessions.Add(reader.GetInt16(0));
        Assert.AreEqual(1, sessions.Count, "Only the isolated test lock session may be killed.");
        using var kill = control.CreateCommand();
        kill.CommandText = $"KILL {sessions[0]}";
        await kill.ExecuteNonQueryAsync();
    }

    [TestMethod]
    [Timeout(90_000)]
    public async Task SeparateProcessExcludesAndReleasesAfterAbruptExit()
    {
        using var provider = CreateProvider();
        var locks = provider.GetRequiredService<IStateflowsLock>();
        await using var first = await locks.AquireLockAsync(Id, Timeout);
        var pipeName = $"stateflows-lock-{Guid.NewGuid():N}";
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Action.IntegrationTests.csproj"));
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "test", project, "--no-build", "--no-restore", "--filter",
                     "FullyQualifiedName~SqlServerNativeLock.SeparateProcessWorker", "--verbosity", "quiet" })
            start.ArgumentList.Add(argument);
        start.Environment["STATEFLOWS_SQLSERVER_CHILD_PIPE"] = pipeName;
        start.Environment["STATEFLOWS_SQLSERVER_CHILD_ID"] = runId;
        start.Environment["STATEFLOWS_SQLSERVER"] = connectionString;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the SQL lock worker.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await pipe.WaitForConnectionAsync(timeout.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            var childPid = await reader.ReadLineAsync().WaitAsync(Timeout);
            Assert.AreNotEqual(Environment.ProcessId.ToString(), childPid);
            await writer.WriteLineAsync("try");
            Assert.AreEqual("blocked", await reader.ReadLineAsync().WaitAsync(Timeout));
            await first.DisposeAsync();
            await writer.WriteLineAsync("try");
            Assert.AreEqual("acquired", await reader.ReadLineAsync().WaitAsync(Timeout));
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => locks.AquireLockAsync(Id, TimeSpan.FromMilliseconds(500)));
            await writer.WriteLineAsync("exit");
            Assert.IsNull(await reader.ReadLineAsync().WaitAsync(Timeout));
            await using var recovered = await locks.AquireLockAsync(Id, Timeout);
        }
        finally
        {
            await pipe.DisposeAsync();
        }
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.AreNotEqual(0, process.ExitCode, $"The intentionally terminated worker unexpectedly completed normally.\n{await stdout}\n{await stderr}");
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SeparateProcessWorker()
    {
        var pipeName = Environment.GetEnvironmentVariable("STATEFLOWS_SQLSERVER_CHILD_PIPE");
        var instance = Environment.GetEnvironmentVariable("STATEFLOWS_SQLSERVER_CHILD_ID");
        if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(instance))
            Assert.Inconclusive("Worker is invoked only by the separate-process test.");
        using var provider = CreateProvider();
        var locks = provider.GetRequiredService<IStateflowsLock>();
        var id = new BehaviorId(BehaviorType.StateMachine, "native-sql-lock-test", instance);
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(15_000);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(Environment.ProcessId.ToString());
        Assert.AreEqual("try", await reader.ReadLineAsync().WaitAsync(Timeout));
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => locks.AquireLockAsync(id, TimeSpan.FromMilliseconds(500)));
        await writer.WriteLineAsync("blocked");
        Assert.AreEqual("try", await reader.ReadLineAsync().WaitAsync(Timeout));
        await using var handle = await locks.AquireLockAsync(id, Timeout);
        await writer.WriteLineAsync("acquired");
        Assert.AreEqual("exit", await reader.ReadLineAsync().WaitAsync(Timeout));
        Environment.Exit(0);
    }
}
