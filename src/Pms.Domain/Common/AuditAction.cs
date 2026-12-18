namespace Pms.Domain.Common;

public enum AuditAction
{
    Create = 1,
    Update = 2,
    Void = 3,
    Adjust = 4,
    StatusChange = 5,
    /// <summary>Only for link rows (role/permission/property assignments). Entities are never hard-deleted.</summary>
    Delete = 6,
    /// <summary>Two guest profiles were merged (summary row; the moved rows are audited as Update).</summary>
    Merge = 7,
    /// <summary>Someone viewed sensitive data (an identity-document number or scan). Nothing is changed.</summary>
    SensitiveRead = 8,
}

public enum ActorType
{
    System = 0,
    User = 1,
    ApiClient = 2,
    /// <summary>Phase 9: a vendor webhook signed with an interface's secret (the actor id is the interface config id).</summary>
    Integration = 3,
}
