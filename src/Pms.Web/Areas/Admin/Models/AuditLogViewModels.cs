using System.Text.Json;
using Pms.Contracts.Auditing;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Models;

public sealed record AuditLogsIndexViewModel(PagedViewModel<AuditLogRowViewModel> List, AuditLogListQuery Filter, IReadOnlyList<string> Entities,
    bool CanSeeSystem)
{
    public static readonly string[] Actions = ["Create", "Update", "Void", "Adjust", "StatusChange", "Delete", "Merge", "SensitiveRead"];
}

public sealed record AuditLogRowViewModel(Guid Id, DateTime TimestampUtc, string Entity, string EntityId, string Action, string Actor, string ActorType,
    string? CorrelationId)
{
    public static AuditLogRowViewModel From(AuditLogItem a) =>
        new(a.Id, a.TimestampUtc, a.EntityName, a.EntityId, a.Action, a.Actor, a.ActorType, a.CorrelationId);

    public string BadgeClass => Action switch
    {
        "Create" => "text-bg-success",
        "Void" or "Delete" => "text-bg-danger",
        "Adjust" or "Merge" => "text-bg-warning",
        "SensitiveRead" => "text-bg-info",
        _ => "text-bg-secondary",
    };
}

/// <summary>One audit row: its values side by side, one line per property that was recorded.</summary>
public sealed record AuditLogDetailViewModel(AuditLogRowViewModel Row, string? IpAddress, IReadOnlyList<AuditValueRow> Values)
{
    public static AuditLogDetailViewModel From(AuditLogDetail d)
    {
        var before = Flatten(d.OldValues);
        var after = Flatten(d.NewValues);
        var rows = before.Keys.Union(after.Keys).Order(StringComparer.Ordinal)
            .Select(k => new AuditValueRow(k, before.GetValueOrDefault(k), after.GetValueOrDefault(k)))
            .ToList();
        return new AuditLogDetailViewModel(AuditLogRowViewModel.From(d.Item), d.Item.IpAddress, rows);
    }

    private static Dictionary<string, string?> Flatten(string? json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { result["(value)"] = doc.RootElement.ToString(); return result; }
            foreach (var p in doc.RootElement.EnumerateObject())
                result[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => p.Value.GetString(),
                    _ => p.Value.GetRawText(),
                };
        }
        catch (JsonException) { result["(value)"] = json; }
        return result;
    }
}

public sealed record AuditValueRow(string Name, string? Old, string? New)
{
    public bool Changed => !string.Equals(Old, New, StringComparison.Ordinal);
}
