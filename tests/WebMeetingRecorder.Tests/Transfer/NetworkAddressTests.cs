using System.Net;
using Xunit;

namespace WebMeetingRecorder.Tests;

public class NetworkAddressTests
{
    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.168.1.2", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::ffff:192.168.1.2", true)]
    [InlineData("::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("11.0.0.1", false)]
    public void IsPrivate_Ranges(string ip, bool expected) =>
        Assert.Equal(expected, NetworkAddress.IsPrivate(IPAddress.Parse(ip)));
}
