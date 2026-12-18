using System.Net;
using Pms.Infrastructure.Integrations;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 10 (S5): outbound interface calls never reach the server's own network.</summary>
public sealed class OutboundAddressGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.5")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")] // cloud metadata
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:10.0.0.1")]   // IPv4-mapped private
    public void Private_and_special_addresses_are_refused(string address) =>
        OutboundAddressGuard.IsPublic(IPAddress.Parse(address)).ShouldBeFalse();

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("203.0.113.7")]
    [InlineData("2606:4700:4700::1111")]
    public void Public_addresses_are_allowed(string address) =>
        OutboundAddressGuard.IsPublic(IPAddress.Parse(address)).ShouldBeTrue();

    [Theory]
    [InlineData("http://127.0.0.1:9/hook")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://localhost:9/hook")]
    public async Task The_handler_refuses_before_connecting(string url)
    {
        using var client = new HttpClient(OutboundAddressGuard.CreateHandler());
        var e = await Should.ThrowAsync<HttpRequestException>(() => client.GetAsync(url, TestContext.Current.CancellationToken));
        (e.Message + e.InnerException?.Message).ShouldContain("not a public internet address");
    }
}
