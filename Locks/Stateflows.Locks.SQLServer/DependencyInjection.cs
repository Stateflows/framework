using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Exceptions;
using Stateflows.Common.Extensions;
using Stateflows.Common.Interfaces;
using Stateflows.Common.Lock;
using Stateflows.Common.Registration.Interfaces;
using Stateflows.Locks.SQLServer;

namespace Stateflows
{
    /// <summary>Registers SQL Server application locks for Stateflows.</summary>
    public static class SqlServerLockDependencyInjection
    {
        /// <summary>Uses the supplied connection string for SQL Server application locks.</summary>
        /// <param name="builder">The Stateflows builder.</param>
        /// <param name="connectionString">The SQL Server database connection string.</param>
        /// <returns>The Stateflows builder.</returns>
        public static IStateflowsBuilder AddSqlServerLock(this IStateflowsBuilder builder, string connectionString)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
            return builder.AddSqlServerLock(_ => Task.FromResult(connectionString));
        }

        /// <summary>Resolves the connection string in the current tenant context for each lock.</summary>
        /// <param name="builder">The Stateflows builder.</param>
        /// <param name="connectionStringFactory">An asynchronous tenant-aware connection string factory.</param>
        /// <returns>The Stateflows builder.</returns>
        public static IStateflowsBuilder AddSqlServerLock(
            this IStateflowsBuilder builder, Func<IServiceProvider, Task<string>> connectionStringFactory)
        {
            ArgumentNullException.ThrowIfNull(connectionStringFactory);
            if (builder.ServiceCollection.IsServiceRegistered<IStateflowsLock>())
                throw new StateflowsDefinitionException("Another Stateflows lock already registered");

            builder.ServiceCollection
                .AddSingleton<LocalLockGate>()
                .AddScoped<IStateflowsLock>(services => new SqlServerLockService(
                    () => connectionStringFactory(services),
                    services.GetRequiredService<LocalLockGate>(),
                    services.GetRequiredService<ITenantAccessor>(),
                    services.GetRequiredService<IStateflowsTenantProvider>(),
                    services.GetRequiredService<ILogger<SqlServerLockHandle>>()));
            return builder;
        }
    }
}
