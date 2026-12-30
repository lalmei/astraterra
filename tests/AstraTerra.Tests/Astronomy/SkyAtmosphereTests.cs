using AstraTerra.Astronomy;
using Xunit;

namespace AstraTerra.Tests.Astronomy;

public sealed class SkyAtmosphereTests
{
    [Fact]
    public void Airmass_Is_One_Overhead_And_About_Thirty_Eight_At_The_Horizon()
    {
        Assert.Equal(1.0, SkyAtmosphere.Airmass(90.0), 3);
        Assert.InRange(SkyAtmosphere.Airmass(0.0), 37.0, 39.0);
        Assert.Equal(SkyAtmosphere.Airmass(0.0), SkyAtmosphere.Airmass(-5.0));
        Assert.InRange(SkyAtmosphere.Airmass(30.0), 1.99, 2.01);
    }

    [Fact]
    public void A_Body_Overhead_Is_Drawn_As_Authored_On_A_Clear_Night()
    {
        var look = SkyAtmosphere.LookAt(90.0, SkyAir.ClearNight);

        Assert.Equal(1f, look.Red, 3);
        Assert.Equal(1f, look.Green, 3);
        Assert.Equal(1f, look.Blue, 3);
        Assert.Equal(1f, look.Opacity, 3);
    }

    [Fact]
    public void A_Low_Body_Is_Dimmer_And_Loses_Blue_First()
    {
        var (red, green, blue) = SkyAtmosphere.Transmission(5.0);

        Assert.True(red < 1.0);
        Assert.True(red > green);
        Assert.True(green > blue);

        var (lowRed, _, lowBlue) = SkyAtmosphere.Transmission(2.0);
        Assert.True(lowRed < red);
        Assert.True(lowBlue / lowRed < blue / red);
    }

    [Fact]
    public void The_Day_Veil_Takes_A_Quarter_Overhead_And_Almost_All_Near_The_Horizon()
    {
        Assert.Equal(0.0, SkyAtmosphere.DayVeil(45.0, 0.0));
        Assert.Equal(SkyAtmosphere.DayVeilAtZenith, SkyAtmosphere.DayVeil(90.0, 1.0), 3);
        Assert.True(SkyAtmosphere.DayVeil(1.0, 1.0) > 0.99);
        Assert.Equal(SkyAtmosphere.DayVeil(30.0, 1.0) / 2.0, SkyAtmosphere.DayVeil(30.0, 0.5), 6);
    }

    [Fact]
    public void The_Horizon_Day_Veil_Leaves_The_Zenith_Alone()
    {
        Assert.Equal(1.0, SkyAtmosphere.HorizonDayOpacity(90.0, 1.0), 6);
        Assert.Equal(1.0, SkyAtmosphere.HorizonDayOpacity(5.0, 0.0), 6);
        Assert.True(SkyAtmosphere.HorizonDayOpacity(20.0, 1.0) < 1.0);
        Assert.True(SkyAtmosphere.HorizonDayOpacity(2.0, 1.0) < SkyAtmosphere.HorizonDayOpacity(20.0, 1.0));
        Assert.True(SkyAtmosphere.HorizonDayOpacity(20.0, 0.5) > SkyAtmosphere.HorizonDayOpacity(20.0, 1.0));
    }

    [Fact]
    public void Clear_Weather_Hides_Nothing_And_Overcast_Hides_Most()
    {
        Assert.Equal(1f, SkyAtmosphere.WeatherOpacity(SkyAir.ClearNight));
        Assert.Equal(1f - (float)SkyWeather.CloudVeil, SkyAtmosphere.WeatherOpacity(new SkyAir(0.0, 1.0, 1.0)), 5);
        Assert.Equal(0f, SkyAtmosphere.WeatherOpacity(new SkyAir(0.0, 0.1, 28.0, 1.0)));
    }

    [Fact]
    public void The_Day_Sky_Tints_A_Body_Towards_Blue_But_Only_Veils_It_Below_The_Zenith()
    {
        var night = SkyAtmosphere.LookAt(90.0, SkyAir.ClearNight);
        var day = SkyAtmosphere.LookAt(90.0, new SkyAir(1.0, 0.0, 1.0));
        var lowDay = SkyAtmosphere.LookAt(15.0, new SkyAir(1.0, 0.0, 1.0));

        Assert.True(day.Red < night.Red);
        Assert.True(day.Green < night.Green);
        Assert.Equal(night.Blue, day.Blue);
        Assert.Equal(night.Opacity, day.Opacity, 5);
        Assert.True(lowDay.Opacity < day.Opacity);
    }

    [Fact]
    public void The_Look_Is_The_Clear_Look_Times_The_Weather()
    {
        var air = new SkyAir(0.6, 0.4, 5.0);
        var full = SkyAtmosphere.LookAt(20.0, air);
        var clear = SkyAtmosphere.LookAt(20.0, air with { CloudDensity = 0.0, FogRatio = 1.0 });

        Assert.Equal(full.Opacity, clear.Opacity * SkyAtmosphere.WeatherOpacity(air), 5);
        Assert.Equal(full.Red, clear.Red, 5);
    }

    [Fact]
    public void Seeing_Grows_Towards_The_Horizon_And_Stays_Bounded()
    {
        Assert.Equal(SkyAtmosphere.SeeingAtZenithDeg, SkyAtmosphere.SeeingAmplitudeDeg(90.0), 5);
        Assert.True(SkyAtmosphere.SeeingAmplitudeDeg(10.0) > SkyAtmosphere.SeeingAmplitudeDeg(60.0));
        Assert.True(SkyAtmosphere.SeeingAmplitudeDeg(0.0) <= SkyAtmosphere.SeeingMaxDeg);

        for (var step = 0; step < 200; step++)
        {
            var (x, y) = SkyAtmosphere.SeeingOffsetDeg(step * 0.037, 12345, 15.0);
            Assert.InRange(Math.Abs(x), 0.0, SkyAtmosphere.SeeingAmplitudeDeg(15.0) + 1e-12);
            Assert.InRange(Math.Abs(y), 0.0, SkyAtmosphere.SeeingAmplitudeDeg(15.0) + 1e-12);
        }
    }

    [Fact]
    public void Seeing_Moves_And_Two_Seeds_Do_Not_Move_In_Step()
    {
        var first = SkyAtmosphere.SeeingOffsetDeg(1.0, 1, 30.0);
        var later = SkyAtmosphere.SeeingOffsetDeg(1.1, 1, 30.0);
        var other = SkyAtmosphere.SeeingOffsetDeg(1.0, 9999, 30.0);

        Assert.NotEqual(first, later);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void The_Shader_Uses_The_Same_Numbers()
    {
        var shader = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "assets", "astraterra", "shaders", "astranearbody.fsh"));

        Assert.Contains("vec3(.06,.10,.17)", shader);
        Assert.Contains("1.0-.12*day,1.0-.05*day", shader);
        Assert.Contains(".50572*pow(a+6.07995,-1.6364)", shader);
        // A body in front of the sun keeps hiding it: the veils stop short of it.
        Assert.Contains("smoothstep(.997564,.998441,dot(ray,sunDir))", shader);
        var depth = -Math.Log(1.0 - SkyAtmosphere.DayVeilAtZenith);
        Assert.Contains(depth.ToString("0.00000000", System.Globalization.CultureInfo.InvariantCulture)[1..], shader);
        Assert.Equal(0.06, SkyAtmosphere.ExtinctionRed);
        Assert.Equal(0.10, SkyAtmosphere.ExtinctionGreen);
        Assert.Equal(0.17, SkyAtmosphere.ExtinctionBlue);
        Assert.Equal(0.12f, SkyAtmosphere.DayTintRed);
        Assert.Equal(0.05f, SkyAtmosphere.DayTintGreen);
    }

    [Fact]
    public void The_Air_Is_On_Until_A_Server_Turns_It_Off()
    {
        Assert.True(new LongitudeAwareSunConfigPacket().SkyAtmosphereEnabled);
        try
        {
            SkyAtmospherePolicy.ServerEnabled = false;
            SkyAtmospherePolicy.Reset();
            Assert.True(SkyAtmospherePolicy.ServerEnabled);
        }
        finally
        {
            SkyAtmospherePolicy.Reset();
        }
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
