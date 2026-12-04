using System;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Stateflows.Common.Interfaces;

namespace Stateflows.Common.Classes
{
    internal class ExecutionToken
    {
        public BehaviorId TargetId { get; private set; }

        public IServiceProvider ServiceProvider { get; private set; }

        public EventHolder EventHolder { get; private set; }

        public string TenantId { get; }

        public EventWaitHandle Handled { get; } = new(false, EventResetMode.AutoReset);

        public EventStatus Status { get; set; }

        public List<Exception> Exceptions { get; set; } = [];

        public Dictionary<object, EventHolder> Responses { get; set; } = new();

        public EventValidation Validation { get; internal set; }
        
        public ExecutionToken(BehaviorId targetId, EventHolder eventHolder, IServiceProvider serviceProvider, string tenantId)
        {
            TargetId = targetId;
            EventHolder = eventHolder;
            ServiceProvider = serviceProvider;
            TenantId = tenantId;
        }

        public static async Task<ExecutionToken> CreateAsync(BehaviorId targetId, EventHolder eventHolder, IServiceProvider serviceProvider)
        {
            var provider = serviceProvider.GetRequiredService<IStateflowsTenantProvider>();
            var tenantId = provider.GetCurrentTenantId();
            var tenants = await provider.GetAllTenantsAsync();
            if (string.IsNullOrWhiteSpace(tenantId) || !tenants.Contains(tenantId, StringComparer.Ordinal))
                throw new InvalidOperationException($"Tenant '{tenantId}' is not registered.");
            return new ExecutionToken(targetId, eventHolder, serviceProvider, tenantId);
        }
    }
}
