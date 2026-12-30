using System.Reflection;
using System.Text.Json;
using AstraTerra.Astronomy;
using AstraTerra.Config;
using ProtoBuf;
using Xunit;

namespace AstraTerra.Tests.Config;

public sealed class SunShapeTests
{
    [Theory]
    [InlineData("square", SunShape.Square)]
    [InlineData("VANILLA", SunShape.Square)]
    [InlineData(" round ", SunShape.Round)]
    [InlineData("disc", SunShape.Round)]
    public void Shapes_Parse(string value, SunShape expected)
    {
        Assert.True(SunShapeParser.TryParse(value, out var shape));
        Assert.Equal(expected, shape);
    }

    [Fact]
    public void The_Default_Is_The_Game_Square()
    {
        var config = new AstraTerraConfig();
        Assert.Equal(SunShape.Square, config.GetSunShape());
        Assert.Equal(SunShape.Square, SunShapeParser.ParseOrDefault("triangle"));
        Assert.Equal(string.Empty, config.ServerDefaultSunShape);
    }

    [Fact]
    public void A_Server_Default_Applies_Until_The_Player_Chooses()
    {
        var config = new AstraTerraConfig();
        config.ApplyServerSunShape("round");
        Assert.Equal(SunShape.Round, config.GetSunShape());

        config.ChooseSunShape(SunShape.Square);
        Assert.Equal(SunShape.Square, config.GetSunShape());
        Assert.True(config.SunShapeChosen);

        config.ApplyServerSunShape("round");
        Assert.Equal(SunShape.Square, config.GetSunShape());
    }

    [Fact]
    public void Saving_Another_Setting_Does_Not_Keep_The_Server_Default()
    {
        var config = new AstraTerraConfig();
        config.ApplyServerSunShape("round");
        config.SkyGridMode = "horizontal";

        var reloaded = JsonSerializer.Deserialize<AstraTerraConfig>(JsonSerializer.Serialize(config))!;
        Assert.Equal("square", reloaded.SunShape);
        Assert.False(reloaded.SunShapeChosen);
        Assert.Equal(SunShape.Square, reloaded.GetSunShape());

        config.ApplyServerSunShape(null);
        Assert.Equal(SunShape.Square, config.GetSunShape());
    }

    [Fact]
    public void The_Server_Default_Travels_In_Its_Own_Field()
    {
        var field = typeof(LongitudeAwareSunConfigPacket).GetField(nameof(LongitudeAwareSunConfigPacket.DefaultSunShape))!;
        Assert.Equal(7, field.GetCustomAttribute<ProtoMemberAttribute>()!.Tag);
    }

    [Fact]
    public void The_Round_Sun_Is_A_Disc_The_Size_Of_The_Square()
    {
        var path = Path.Combine(RepositoryRoot(), "assets", "astraterra", "textures", "environment", "sun-round.png");
        Assert.True(File.Exists(path));
        var generator = File.ReadAllText(Path.Combine(RepositoryRoot(), "tools", "generate_round_sun.py"));
        Assert.Contains("CORE_RADIUS = 48.0", generator);
        Assert.Contains("SIZE = 256", generator);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AstraTerra.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("AstraTerra.sln not found");
    }
}
