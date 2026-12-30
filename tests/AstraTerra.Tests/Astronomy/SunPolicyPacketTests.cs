using AstraTerra.Astronomy;
using ProtoBuf;
using Xunit;

namespace AstraTerra.Tests.Astronomy;

public sealed class SunPolicyPacketTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_Server_World_Tilt_Choice_Reaches_The_Client(bool enabled)
    {
        var sent = new LongitudeAwareSunConfigPacket { Enabled = true, WorldTiltEnabled = enabled };

        using var stream = new MemoryStream();
        Serializer.Serialize(stream, sent);
        stream.Position = 0;
        var received = Serializer.Deserialize<LongitudeAwareSunConfigPacket>(stream);

        Assert.Equal(enabled, received.WorldTiltEnabled);
    }
}
