using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Stateflows.Common.Engine;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Tenant
{
    internal class TenantExecutor : IStateflowsTenantExecutor
    {
        private readonly IStateflowsTenantProvider TenantsProvider;
        private readonly ITenantAccessor TenantAccessor;
        private readonly CommonInterceptor Interceptor;
        private readonly ILogger<TenantExecutor> Logger;
        private readonly bool validateTenant;

        public TenantExecutor(IStateflowsTenantProvider tenantsProvider, ITenantAccessor tenantAccessor, CommonInterceptor interceptor, ILogger<TenantExecutor> logger, bool validateTenant = false)
        {
            TenantsProvider = tenantsProvider;
            TenantAccessor = tenantAccessor;
            Interceptor = interceptor;
            Logger = logger;
            this.validateTenant = validateTenant;
        }

        public async Task ExecuteByTenantsAsync(Func<Task> tenantAction)
        {
            var tenantIds = await TenantsProvider.GetAllTenantsAsync();
            var failures = new List<Exception>();

            foreach (var tenantId in tenantIds)
            {
                try
                {
                    await ExecuteByTenantAsync(tenantId, tenantAction);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }
            if (failures.Count != 0)
                throw new AggregateException("One or more tenant operations failed.", failures);
        }

        public async Task ExecuteByTenantAsync(string tenantId, Func<Task> tenantAction)
        {
            if (validateTenant && (string.IsNullOrWhiteSpace(tenantId) ||
                !(await TenantsProvider.GetAllTenantsAsync()).Contains(tenantId, StringComparer.Ordinal)))
                throw new InvalidOperationException($"Tenant '{tenantId}' is not registered.");
            var previousTenant = TenantAccessor.CurrentTenantId;
            TenantAccessor.CurrentTenantId = tenantId;
            try
            {
                var invoked = false;
                await Interceptor.ExecuteAsync(tenantId, async () =>
                {
                    invoked = true;
                    await tenantAction();
                });
                if (validateTenant && !invoked)
                    throw new InvalidOperationException("The tenant interceptor did not execute the tenant operation.");
            }
            catch (Exception e)
            {
                Logger.LogError(LogTemplates.ExceptionLogTemplate, typeof(TenantExecutor).FullName, nameof(ExecuteByTenantAsync), e);
                if (validateTenant)
                    throw;
            }
            finally
            {
                TenantAccessor.CurrentTenantId = previousTenant;
            }
        }
    }
}
