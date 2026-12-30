using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using Excise.TestSupport;

namespace Excise.Core.Tests.TestSupport;

public class WatchedAddressTests
{
    [Fact]
    public void ARequestForTheAddress_IsAVisit()
    {
        using var web = new WatchedAddress();
        using var client = Connect(web);
        Send(client, $"GET {new Uri(web.Url + "/page").PathAndQuery} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");

        web.TakeVisits().Should().ContainSingle().Which.Should().Contain("/page HTTP/1.1");
        web.TakeVisits().Should().BeEmpty("each visit is reported once");
    }

    /// <summary>#2834: a program that tries every open port made a test of Excise fail.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n")]
    public void AProgramThatOnlyTriesThePort_IsNoVisit(string request)
    {
        using var web = new WatchedAddress();
        using (var client = Connect(web))
            Send(client, request);

        web.TakeVisits().Should().BeEmpty();
    }

    [Fact]
    public void AVisitorThatStaysAndSaysNothing_IsAVisit()
    {
        using var web = new WatchedAddress();
        using var client = Connect(web);

        web.TakeVisits().Should().ContainSingle();
    }

    private static TcpClient Connect(WatchedAddress web) => new("127.0.0.1", new Uri(web.Url).Port);

    private static void Send(TcpClient client, string request) => client.GetStream().Write(Encoding.ASCII.GetBytes(request));
}
