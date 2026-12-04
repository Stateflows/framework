# Stateflows SQL Server locks

Register this package instead of `AddDistributedLock`:

```csharp
services.AddStateflows(builder => builder
    .AddSqlServerLock(serviceProvider => GetTenantConnectionStringAsync(serviceProvider))
    .AddLegacyRuntime());
```

The factory runs for each acquisition under the current tenant context. All processes
for one tenant must select the same SQL Server database and use this provider.
The SQL login must be able to connect and use `sp_getapplock` and `sp_releaseapplock`
as `public`. The provider uses session-owned application locks and a dedicated,
non-pooled connection per held lock. It checks lock ownership every second and
signals lock loss on a failed check or connection closure. Connection pooling,
automatic connection recovery, and ambient transaction enlistment are disabled
for lock connections to preserve the session-owned lock lifecycle.

The local gate prevents same-key followers within one service provider from opening
additional connections. Different processes and keys still consume separate SQL
connections. Configure SQL Server and client connection limits accordingly.
For a positive acquisition timeout, the remaining budget is applied to local
waiting, the connection-string factory, connection opening, and SQL lock waiting.
A zero timeout attempts the SQL lock without waiting after opening a connection.
A timed-out factory is not canceled and must clean up any work it started. SQL
command and network failure handling can extend the observed duration beyond
that timeout.

Do not run this provider concurrently with the `DistributedLock` provider for the
same behaviors: their SQL resource names differ and do not exclude each other.
Coordinate deployment so all old workers are stopped before starting new workers.

Lock-loss detection is not fencing: detection can be delayed by a network failure,
and already-running external effects may complete. Stateflows cancels cooperatively;
it cannot roll back external side effects. Monitor SQL connectivity and test failure
handling in the target environment.
