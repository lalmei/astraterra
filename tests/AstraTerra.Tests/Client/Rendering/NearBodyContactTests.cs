using Xunit;

namespace AstraTerra.Tests.Client.Rendering;

public sealed class NearBodyContactTests
{
    [Fact]
    public void A_Farther_Body_Fades_Under_The_Nearer_Edge()
    {
        var shader = File.ReadAllText(Path.Combine(RepositoryRoot(), "assets", "astraterra", "shaders", "astranearbody.fsh"));

        Assert.Contains("float cover = 1.0-smoothstep(-w,w,edge);", shader);
        Assert.Contains("return vec4(colour,a*(1.0-front)/max(1e-4,1.0-front*a));", shader);
        Assert.DoesNotContain("edge < -pixel*z*.6) discard;", shader);
    }

    [Theory]
    [InlineData(0.6, 0.0)]
    [InlineData(0.6, 0.25)]
    [InlineData(0.6, 0.5)]
    [InlineData(0.6, 0.9)]
    [InlineData(0.3, 0.5)]
    public void Two_Equal_Layers_Blend_Like_One_Across_The_Edge(double opacity, double cover)
    {
        // The farther body first, then the nearer one over it, both at the same opacity.
        const double sky = 1.0, far = 0.2, near = 0.1;
        var farAlpha = opacity * (1.0 - cover) / (1.0 - cover * opacity);
        var afterFar = (farAlpha * far) + ((1.0 - farAlpha) * sky);
        var nearAlpha = cover * opacity;
        var shown = (nearAlpha * near) + ((1.0 - nearAlpha) * afterFar);

        // What the edge should show: the nearer body where it covers, the farther one elsewhere.
        var expected = (cover * ((opacity * near) + ((1.0 - opacity) * sky)))
            + ((1.0 - cover) * ((opacity * far) + ((1.0 - opacity) * sky)));
        Assert.Equal(expected, shown, 9);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AstraTerra.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
