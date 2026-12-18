using Pms.Contracts.Common;

namespace Pms.Infrastructure.Web;

/// <summary>Claim names used by the API's authentication handlers (same names as the access token: see <see cref="PmsClaims"/>).</summary>
public static class PmsClaimTypes
{
    public const string ActorType = PmsClaims.ActorType;
    public const string SecurityStamp = PmsClaims.SecurityStamp;
    public const string DisplayName = PmsClaims.DisplayName;
    /// <summary>Phase 9: the one property an interface key or a signed webhook belongs to (used when X-Property-Id is absent).</summary>
    public const string BoundProperty = "pms_bound_property";
}
