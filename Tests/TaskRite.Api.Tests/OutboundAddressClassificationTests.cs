using System.Net;
using TaskRite.Api.Application.Security;
using Xunit;

namespace TaskRite.Api.Tests;

public sealed class OutboundAddressClassificationTests
{
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.0")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.0")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.0.1.0")]
    [InlineData("192.0.3.0")]
    [InlineData("192.167.0.1")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.0")]
    [InlineData("198.51.101.0")]
    [InlineData("203.0.114.0")]
    [InlineData("223.255.255.255")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2001:30::1")]
    public void Public_addresses_are_allowed_in_every_mode(string address)
    {
        Assert.True(IsAllowed(address, OutboundEgressModes.AllowList));
        Assert.True(IsAllowed(address, OutboundEgressModes.AllowPrivateNetworks));
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.0")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    public void Private_addresses_need_the_private_network_mode(string address)
    {
        Assert.False(IsAllowed(address, OutboundEgressModes.AllowList));
        Assert.True(IsAllowed(address, OutboundEgressModes.AllowPrivateNetworks));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.0")]
    [InlineData("100.127.255.255")]
    [InlineData("192.0.0.1")]
    [InlineData("192.0.2.1")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("::a00:1")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2001:0:a00:1::")]
    [InlineData("2001:2::1")]
    [InlineData("2001:10::1")]
    [InlineData("2001:2f:ffff::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:a00:1::")]
    [InlineData("4000::1")]
    public void Special_addresses_are_refused_in_every_mode(string address)
    {
        Assert.False(IsAllowed(address, OutboundEgressModes.AllowList));
        Assert.False(IsAllowed(address, OutboundEgressModes.AllowPrivateNetworks));
    }

    private static bool IsAllowed(string address, string mode)
        => OutboundUrlGuard.IsAddressAllowed(IPAddress.Parse(address), new OutboundEgressOptions { Mode = mode });
}
