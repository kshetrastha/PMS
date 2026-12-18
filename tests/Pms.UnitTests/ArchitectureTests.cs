using System.Xml.Linq;
using NetArchTest.Rules;
using Shouldly;

namespace Pms.UnitTests;

public class ArchitectureTests
{
    private static readonly System.Reflection.Assembly Domain = typeof(Pms.Domain.Common.BaseEntity).Assembly;
    private static readonly System.Reflection.Assembly Contracts = typeof(Pms.Contracts.Common.PagedResponse<>).Assembly;
    private static readonly System.Reflection.Assembly Application = typeof(Pms.Application.DependencyInjection).Assembly;
    private static readonly System.Reflection.Assembly Infrastructure = typeof(Pms.Infrastructure.DependencyInjection).Assembly;
    private static readonly System.Reflection.Assembly Api = typeof(Pms.Api.Program).Assembly;
    private static readonly System.Reflection.Assembly Web = typeof(Pms.Web.Program).Assembly;

    [Fact]
    public void Domain_depends_on_nothing_else() =>
        Types.InAssembly(Domain).ShouldNot()
            .HaveDependencyOnAny("Pms.Application", "Pms.Infrastructure", "Pms.Web", "Pms.Api", "Pms.Contracts", "Microsoft.EntityFrameworkCore", "MediatR")
            .GetResult().IsSuccessful.ShouldBeTrue();

    [Fact]
    public void Contracts_are_plain_dtos_without_dependencies()
    {
        Contracts.GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => n.StartsWith("Pms.", StringComparison.Ordinal) || n.StartsWith("Microsoft.", StringComparison.Ordinal) && n != "Microsoft.CSharp")
            .ShouldBeEmpty();
    }

    [Fact]
    public void Application_does_not_depend_on_outer_layers() =>
        Types.InAssembly(Application).ShouldNot()
            .HaveDependencyOnAny("Pms.Infrastructure", "Pms.Web", "Pms.Api", "Npgsql", "Microsoft.AspNetCore")
            .GetResult().IsSuccessful.ShouldBeTrue();

    [Fact]
    public void Infrastructure_does_not_depend_on_hosts() =>
        Types.InAssembly(Infrastructure).ShouldNot()
            .HaveDependencyOnAny("Pms.Web", "Pms.Api")
            .GetResult().IsSuccessful.ShouldBeTrue();

    [Fact]
    public void Web_references_only_Contracts()
    {
        // Compiled references...
        var pms = Web.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("Pms.", StringComparison.Ordinal)).ToList();
        pms.ShouldBe(["Pms.Contracts"]);

        // ...types...
        Types.InAssembly(Web).ShouldNot()
            .HaveDependencyOnAny("Pms.Domain", "Pms.Application", "Pms.Infrastructure", "MediatR", "Microsoft.EntityFrameworkCore", "Npgsql")
            .GetResult().IsSuccessful.ShouldBeTrue();

        // ...and the project file (so a reference can't sneak in unused).
        var csproj = XDocument.Load(Path.Combine(RepoRoot(), "src", "Pms.Web", "Pms.Web.csproj"));
        csproj.Descendants("ProjectReference").Select(e => Path.GetFileName(e.Attribute("Include")!.Value.Replace('\\', '/')))
            .ShouldBe(["Pms.Contracts.csproj"]);
    }

    /// <summary>
    /// Time (global rule 7, Phase 7 time zones): Domain and Application read the clock only through IDateTimeProvider, business dates through
    /// IBusinessDateProvider, and local time through the property's own zone (PropertyClock), never the server's.
    /// </summary>
    [Fact]
    public void Domain_and_Application_never_read_the_server_clock_or_zone()
    {
        var banned = new System.Text.RegularExpressions.Regex(
            @"\b(DateTime\.(Now|UtcNow|Today)|DateTimeOffset\.(Now|UtcNow)|TimeZoneInfo\.Local|TimeProvider\.System)\b");
        var offenders = new[] { "Pms.Domain", "Pms.Application" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && banned.IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        offenders.ShouldBeEmpty();
    }

    /// <summary>Phase 10 (T3): the Web runs on a server whose calendar day is not the property's. Defaults come from the business date.</summary>
    [Fact]
    public void Web_never_uses_the_server_calendar_day()
    {
        var banned = new System.Text.RegularExpressions.Regex(@"\b(DateTime\.(Now|Today)|DateTimeOffset\.Now|TimeZoneInfo\.Local)\b");
        var offenders = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "Pms.Web"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".cshtml", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && banned.IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();
        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void Api_controllers_never_touch_the_DbContext() =>
        Types.InAssembly(Api).That().ResideInNamespaceContaining("Controllers")
            .ShouldNot().HaveDependencyOnAny("Pms.Infrastructure.Persistence", "Microsoft.EntityFrameworkCore")
            .GetResult().IsSuccessful.ShouldBeTrue();

    [Fact]
    public void Every_api_action_declares_its_authorization()
    {
        var missing = Api.GetTypes()
            .Where(t => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)
                .Select(m => (Type: t, Method: m)))
            .Where(x => !HasAuth(x.Type) && !HasAuth(x.Method))
            .Select(x => $"{x.Type.Name}.{x.Method.Name}")
            .ToList();
        missing.ShouldBeEmpty();

        static bool HasAuth(System.Reflection.MemberInfo m) =>
            m.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true) ||
            m.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Pms.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Pms.slnx not found above " + AppContext.BaseDirectory);
    }
}
