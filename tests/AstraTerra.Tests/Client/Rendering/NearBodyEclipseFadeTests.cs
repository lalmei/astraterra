using AstraTerra.Astronomy.Patches;
using Xunit;

namespace AstraTerra.Tests.Client.Rendering;

public sealed class NearBodyEclipseFadeTests
{
    [Fact]
    public void A_Dim_Limb_Comes_In_With_The_Covered_Sun()
    {
        var root = RepositoryRoot();
        var shader = File.ReadAllText(Path.Combine(root, "assets", "astraterra", "shaders", "astranearbody.fsh"));
        var pass = File.ReadAllText(Path.Combine(root, "src", "AstraTerra", "Client", "Rendering", "NearBodySpherePass.cs"));

        Assert.Contains("uniform float eclipse;", shader);
        Assert.Contains("opacity = max(opacity,clamp(eclipse,0.0,1.0));", shader);
        Assert.Contains("program.Uniform(\"eclipse\", (float)NearBodyLightPatchHost.ObserverSolarObscuration(api.World.Calendar));", pass);
    }

    [Fact]
    public void No_Calendar_Or_Giant_Means_No_Eclipse()
        => Assert.Equal(0.0, NearBodyLightPatchHost.ObserverSolarObscuration(null));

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
