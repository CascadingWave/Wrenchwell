using System.Xml.Linq;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Module boundaries (obligation O10): a module project (backend/src/Wrenchwell.Modules.*) references only
/// SharedKernel, Data, Packs.Contracts, its own Contracts and other modules' .Contracts - never another module's
/// implementation and never a host (Hosting, Api, Worker, Tools).
/// </summary>
public sealed class ModuleReferenceTests
{
    private static readonly string[] AlwaysAllowed = ["Wrenchwell.SharedKernel", "Wrenchwell.Data", "Wrenchwell.Packs.Contracts"];

    public static List<string> Violations(string project, string csprojXml)
    {
        var refs = XDocument.Parse(csprojXml).Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(((string?)r.Attribute("Include") ?? string.Empty).Replace('\\', '/')))
            .ToList();
        var isContracts = project.EndsWith(".Contracts", StringComparison.Ordinal);
        var problems = new List<string>();
        foreach (var r in refs)
        {
            var ok = isContracts
                ? r is "Wrenchwell.SharedKernel" || (r.EndsWith(".Contracts", StringComparison.Ordinal) && r != project)
                : AlwaysAllowed.Contains(r) || (r.StartsWith("Wrenchwell.Modules.", StringComparison.Ordinal) && r.EndsWith(".Contracts", StringComparison.Ordinal));
            if (!ok) problems.Add($"{project} -> {r}");
        }

        return problems;
    }

    public static IEnumerable<(string Project, string Path)> ModuleProjects() =>
        Directory.GetDirectories(Path.Combine(RepoPaths.Backend, "src"), "Wrenchwell.Modules.*")
            .Select(d => (Project: Path.GetFileName(d), Path: Path.Combine(d, Path.GetFileName(d) + ".csproj")))
            .Where(p => File.Exists(p.Path));

    [Fact]
    public void O10_GivenModuleProjects_WhenReadingProjectReferences_ThenOnlyKernelDataAndContracts()
    {
        var projects = ModuleProjects().ToList();
        Assert.True(projects.Count >= 8, $"expected the module and contracts projects, found {projects.Count}");
        var problems = projects.SelectMany(p => Violations(p.Project, File.ReadAllText(p.Path))).ToList();
        Assert.Empty(problems);
    }

    [Theory] // control: the checker flags another module's implementation, a host, and a contracts project leaning on Data
    [InlineData("Wrenchwell.Modules.Access", "../Wrenchwell.Modules.Identity/Wrenchwell.Modules.Identity.csproj")]
    [InlineData("Wrenchwell.Modules.Audit", "../Wrenchwell.Hosting/Wrenchwell.Hosting.csproj")]
    [InlineData("Wrenchwell.Modules.Tenancy", "..\\Wrenchwell.Api\\Wrenchwell.Api.csproj")]
    [InlineData("Wrenchwell.Modules.Identity.Contracts", "../Wrenchwell.Data/Wrenchwell.Data.csproj")]
    public void O10_GivenForbiddenReference_WhenChecking_ThenReported(string project, string include)
    {
        var xml = $"<Project><ItemGroup><ProjectReference Include=\"../Wrenchwell.SharedKernel/Wrenchwell.SharedKernel.csproj\" /><ProjectReference Include=\"{include}\" /></ItemGroup></Project>";
        Assert.Single(Violations(project, xml));
    }
}
