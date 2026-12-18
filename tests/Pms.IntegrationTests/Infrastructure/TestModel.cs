using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Common;
using Pms.Infrastructure.Persistence;

namespace Pms.IntegrationTests.Infrastructure;

/// <summary>Property-scoped sample entity (Phase 0 has no real one yet).</summary>
public sealed class TestNote : BaseEntity, IPropertyScoped
{
    private TestNote() { }
    public TestNote(string text, Guid propertyId = default) { Text = text; PropertyId = propertyId; }
    public Guid PropertyId { get; private set; }
    public string Text { get; set; } = default!;
}

/// <summary>Stand-in for a posted folio line: immutable once inserted, corrected by void/adjust rows.</summary>
public sealed class TestFolioLine : BaseEntity, IPropertyScoped, IImmutableFinancialEntity, IAuditActionSource
{
    private TestFolioLine() { }
    public TestFolioLine(Money amount, DateTime postedAtUtc, AuditAction action = AuditAction.Create, Guid? reverses = null)
    {
        Amount = amount;
        PostedAtUtc = postedAtUtc;
        AuditAction = action;
        ReversesId = reverses;
    }

    public Guid PropertyId { get; private set; }
    public Money Amount { get; set; } = default!;
    public DateTime PostedAtUtc { get; private set; }
    public Guid? ReversesId { get; private set; }
    public AuditAction AuditAction { get; private set; }
}

/// <summary>The real PmsDbContext (same interceptor, filters and configurations) plus the test entities.</summary>
public sealed class TestPmsDbContext(DbContextOptions<TestPmsDbContext> options, ICurrentUser currentUser)
    : PmsDbContext(options, currentUser)
{
    public DbSet<TestNote> Notes => Set<TestNote>();
    public DbSet<TestFolioLine> FolioLines => Set<TestFolioLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TestNote>(b => b.ToTable("test_notes"));
        modelBuilder.Entity<TestFolioLine>(b =>
        {
            b.ToTable("test_folio_lines");
            b.Ignore(x => x.AuditAction);
            b.ComplexProperty(x => x.Amount, m =>
            {
                m.Property(p => p.Amount).HasPrecision(18, 2);
                m.Property(p => p.CurrencyCode).HasMaxLength(3).IsFixedLength();
            });
        });
        base.OnModelCreating(modelBuilder);
    }
}

public sealed class TestCurrentUser : ICurrentUser
{
    public bool IsAuthenticated => ActorId is not null;
    public Guid? ActorId { get; set; } = Guid.NewGuid();
    public ActorType ActorType { get; set; } = ActorType.User;
    public string? UserName { get; set; } = "tester";
    public Guid? PropertyId { get; set; }
    public string? IpAddress { get; set; } = "10.0.0.7";
    public string? CorrelationId { get; set; } = "it-correlation";
}
