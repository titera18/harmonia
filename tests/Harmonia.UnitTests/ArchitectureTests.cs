using System.Reflection;

namespace Harmonia.UnitTests;

/// <summary>Guards the dependency rule: dependencies point inwards, towards the domain.</summary>
public sealed class ArchitectureTests
{
    private static readonly Assembly Domain = typeof(Harmonia.Domain.Analyses.Analysis).Assembly;
    private static readonly Assembly Application = typeof(Harmonia.Application.AnalysisOptions).Assembly;
    private static readonly Assembly Infrastructure = typeof(Harmonia.Infrastructure.DependencyInjection).Assembly;

    [Fact]
    public void Domain_depends_on_nothing_but_the_base_library()
    {
        var references = Names(Domain);

        Assert.DoesNotContain(references, r => r.StartsWith("Harmonia", StringComparison.Ordinal));
        Assert.DoesNotContain(references, r => r.StartsWith("Microsoft.Extensions", StringComparison.Ordinal));
        Assert.DoesNotContain(references, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Application_depends_only_on_the_domain()
    {
        var references = Names(Application);

        Assert.Contains("Harmonia.Domain", references);
        Assert.DoesNotContain("Harmonia.Infrastructure", references);
        Assert.DoesNotContain("Harmonia.Api", references);
        Assert.DoesNotContain(references, r => r.StartsWith("CSnakes", StringComparison.Ordinal));
        Assert.DoesNotContain(references, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Infrastructure_does_not_know_about_http()
    {
        var references = Names(Infrastructure);

        Assert.DoesNotContain("Harmonia.Api", references);
        Assert.DoesNotContain(references, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Python_types_never_leak_out_of_infrastructure()
    {
        var leaking = Infrastructure.GetExportedTypes()
            .Where(t => t.Namespace?.StartsWith("Harmonia.Infrastructure.Python", StringComparison.Ordinal) == true);

        Assert.Empty(leaking);
    }

    private static string[] Names(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();
}
