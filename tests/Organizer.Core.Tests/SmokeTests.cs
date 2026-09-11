using Organizer.Core;

namespace Organizer.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void Core_assembly_reports_a_version()
    {
        CoreAssembly.Version.Should().MatchRegex(@"^\d+\.\d+\.\d+$");
    }
}
