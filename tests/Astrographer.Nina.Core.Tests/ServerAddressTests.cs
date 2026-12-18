using Astrographer.Nina.Core;
using Xunit;

namespace Astrographer.Nina.Core.Tests;

public class ServerAddressTests {
    [Theory]
    [InlineData("https://astrographer.app/", "https://astrographer.app")]
    [InlineData("https://example.com:8443", "https://example.com:8443")]
    [InlineData("http://localhost:9191", "http://localhost:9191")]
    [InlineData("http://127.0.0.1:9191", "http://127.0.0.1:9191")]
    [InlineData("http://192.168.1.20:9191", "http://192.168.1.20:9191")]
    [InlineData("http://10.0.0.5", "http://10.0.0.5")]
    [InlineData("http://172.20.1.1", "http://172.20.1.1")]
    [InlineData("http://imaging-mac.local:9191", "http://imaging-mac.local:9191")]
    [InlineData("http://[::1]:9191", "http://[::1]:9191")]
    public void Https_anywhere_and_http_on_the_local_network_are_allowed(string typed, string kept) {
        Assert.Equal((kept, null), ServerAddress.Check(typed));
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("http://8.8.8.8")]
    [InlineData("http://172.32.0.1")]
    [InlineData("http://localhost.example.com")]
    public void Plain_http_across_the_internet_is_refused(string typed) {
        var (server, problem) = ServerAddress.Check(typed);
        Assert.Null(server);
        Assert.Contains("https://", problem);
    }

    [Theory]
    [InlineData("astrographer.app")]
    [InlineData("ftp://astrographer.app")]
    [InlineData("file:///C:/token")]
    public void Anything_but_a_web_address_is_refused(string typed) {
        Assert.NotNull(ServerAddress.Check(typed).Problem);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Blank_is_astrographer_app(string? typed) {
        Assert.Equal((null, null), ServerAddress.Check(typed));
        Assert.Equal(new Uri("https://astrographer.app/api/app/v1/nina/plugin/"), Api(typed));
    }

    [Fact]
    public void The_api_never_uses_a_refused_address() {
        Assert.Equal(new Uri("https://astrographer.app/api/app/v1/nina/plugin/"), Api("http://example.com"));
    }

    static Uri Api(string? server) {
        var api = new PluginApi(new HttpClient(), server);
        var field = typeof(PluginApi).GetField("baseUri", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (Uri)field.GetValue(api)!;
    }
}
