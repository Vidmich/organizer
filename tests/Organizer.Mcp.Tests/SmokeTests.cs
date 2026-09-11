using Organizer.Mcp;

namespace Organizer.Mcp.Tests;

public class SmokeTests
{
    [Fact]
    public void Server_name_is_organizer()
    {
        McpAssembly.ServerName.Should().Be("organizer");
    }
}
