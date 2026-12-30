using Xunit;

namespace AstraTerra.Tests.Client.Rendering;

public sealed class NearBodySunCoverTests
{
    [Fact]
    public void A_Body_Hides_The_Drawn_Sun_In_Its_Own_Shape()
    {
        var root = RepositoryRoot();
        var shader = File.ReadAllText(Path.Combine(root, "assets", "astraterra", "shaders", "astranearbody.fsh"));
        var pass = File.ReadAllText(Path.Combine(root, "src", "AstraTerra", "Client", "Rendering", "NearBodySpherePass.cs"));

        Assert.Contains("sunHidden = coverage*material.y*drawnSun(ray);", shader);
        Assert.Contains("return texture(sunTex,st).a;", shader);
        Assert.Contains("environment/sun.png", pass);
        Assert.Contains("program.BindTexture2D(\"sunTex\", drawnSun, 2);", pass);
        Assert.Contains("SunShapePatch.CurrentTexture", pass);

        // The game's sun quad: 256 pixels scaled by 0.04, 50 blocks away.
        Assert.Equal(0.1024, 256 * 0.04 / 2.0 / 50.0, 6);
        Assert.Contains("(2.0*.1024)", shader);

        // Without the texture, a disc within 3.2 degrees of the centre, fading out by 4.
        Assert.Contains("return smoothstep(.997564,.998441,d);", shader);
        Assert.Equal(0.998441, Math.Cos(3.2 * Math.PI / 180.0), 6);
        Assert.Equal(0.997564, Math.Cos(4.0 * Math.PI / 180.0), 6);
    }

    [Fact]
    public void The_Bite_Takes_The_Colour_Of_The_Body_Against_The_Sky()
    {
        var root = RepositoryRoot();
        var shader = File.ReadAllText(Path.Combine(root, "assets", "astraterra", "shaders", "astranearbody.fsh"));
        var pass = File.ReadAllText(Path.Combine(root, "src", "AstraTerra", "Client", "Rendering", "NearBodySpherePass.cs"));

        // The body over the sky, painted opaque where it hides the sun.
        Assert.Contains("float hidden = (1.0-a)*sunHidden;", shader);
        Assert.Contains("vec3 behind = skyKnown != 0 ? skyBehind(ray) : vec3(0.0);", shader);
        Assert.Contains("outColor = vec4((outColor.rgb*a+behind*hidden)/max(1e-4,a+hidden),a+hidden);", shader);

        // The sky is read from the textures the game paints it with.
        Assert.Contains("texture(skyTex,vec2(u,pow(max(0.0,1.0-view.y),.25))).rgb", shader);
        Assert.Contains("program.BindTexture2D(\"skyTex\", uniforms.SkyTextureId, 3);", pass);
        Assert.Contains("program.BindTexture2D(\"glowTex\", uniforms.GlowTextureId, 4);", pass);
        Assert.Contains("\"SkyDaylight\"", pass);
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
