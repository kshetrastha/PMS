namespace Pms.Domain.Common;

/// <summary>Never write this property's value to the audit log (secrets, hashes, noisy counters).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditIgnoreAttribute : Attribute;
