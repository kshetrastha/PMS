using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Common;

namespace Pms.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef`. Connection string from PMS_DESIGN_CONNECTION or a local default.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<PmsDbContext>
{
    public PmsDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("PMS_DESIGN_CONNECTION")
                 ?? "Host=localhost;Port=5433;Database=pms;Username=pms_owner;Password=design-time-only";
        var options = new DbContextOptionsBuilder<PmsDbContext>();
        DependencyInjection.ConfigureNpgsql(options, cs);
        return new PmsDbContext(options.Options, new SystemUser());
    }

    private sealed class SystemUser : ICurrentUser
    {
        public bool IsAuthenticated => false;
        public Guid? ActorId => null;
        public ActorType ActorType => ActorType.System;
        public string? UserName => null;
        public Guid? PropertyId => null;
        public string? IpAddress => null;
        public string? CorrelationId => null;
    }
}
