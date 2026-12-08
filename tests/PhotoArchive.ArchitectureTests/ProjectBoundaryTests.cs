using System.Xml.Linq;
using Xunit;

namespace PhotoArchive.ArchitectureTests;

public sealed class ProjectBoundaryTests
{
    [Fact]
    public void Application_has_no_external_dependencies()
    {
        var project = ReadProject("PhotoArchive.Application");

        Assert.Empty(project.Descendants("ProjectReference"));
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Empty(project.Descendants("FrameworkReference"));
    }

    [Fact]
    public void Desktop_composes_application_and_infrastructure()
    {
        var project = ReadProject("PhotoArchive.Desktop");

        Assert.Equal(
            ["../PhotoArchive.Application/PhotoArchive.Application.csproj",
             "../PhotoArchive.Infrastructure/PhotoArchive.Infrastructure.csproj"],
            References(project));
    }

    [Fact]
    public void Infrastructure_depends_only_on_application()
    {
        Assert.Equal(["../PhotoArchive.Application/PhotoArchive.Application.csproj"],
            References(ReadProject("PhotoArchive.Infrastructure")));
    }

    private static string[] References(XDocument project) =>
        project.Descendants("ProjectReference").Select(node => node.Attribute("Include")!.Value)
            .Order(StringComparer.Ordinal).ToArray();

    private static XDocument ReadProject(string name) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "ProjectGraph", name + ".csproj"));
}
