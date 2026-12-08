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
    public void Desktop_can_only_reference_the_application_project()
    {
        var project = ReadProject("PhotoArchive.Desktop");

        var reference = Assert.Single(project.Descendants("ProjectReference"));
        Assert.Equal("../PhotoArchive.Application/PhotoArchive.Application.csproj",
            (string?)reference.Attribute("Include"));
    }

    private static XDocument ReadProject(string name) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "ProjectGraph", name + ".csproj"));
}
