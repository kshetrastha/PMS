namespace Pms.Domain.Identity;

/// <summary>Seeded catalogue entry. The key is the permission string, e.g. "rates.create".</summary>
public class Permission
{
    private Permission() { }

    public Permission(string name, string module, string description)
    {
        Name = name;
        Module = module;
        Description = description;
    }

    public string Name { get; private set; } = default!;
    public string Module { get; private set; } = default!;
    public string Description { get; private set; } = default!;

    public void Describe(string module, string description)
    {
        Module = module;
        Description = description;
    }
}
