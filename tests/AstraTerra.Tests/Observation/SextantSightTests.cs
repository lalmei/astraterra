using AstraTerra.Astronomy;
using AstraTerra.Client.Zoom;
using AstraTerra.Observation;
using Xunit;

namespace AstraTerra.Tests.Observation;

public sealed class SextantSightTests
{
    [Fact]
    public void Bringing_A_Body_Down_Holds_The_Mirror_On_It()
    {
        var sight = new SextantSight(0);

        for (var direct = 40.0; direct > 0.0; direct -= 2.5)
        {
            sight = sight.BringDown(direct, direct - 2.5);
            Assert.Equal(40.0, sight.MirrorAltitudeDeg(direct - 2.5), 9);
        }

        Assert.Equal(40.0, sight.ArmDeg, 9);
        Assert.True(sight.IsInContact(40.0));
    }

    [Theory]
    [InlineData(40.0, 40.2, true)]
    [InlineData(40.0, 39.8, true)]
    [InlineData(40.0, 40.3, false)]
    [InlineData(40.0, 39.7, false)]
    public void Contact_Is_A_Quarter_Degree_Either_Way(double arm, double body, bool expected)
        => Assert.Equal(expected, new SextantSight(arm).IsInContact(body));

    [Fact]
    public void Arm_Stops_At_Both_Ends_Of_The_Scale()
    {
        Assert.Equal(0.0, new SextantSight(1).TurnDrum(-1000).ArmDeg);
        Assert.Equal(SextantSight.ScaleEndDeg, new SextantSight(119).TurnDrum(1000).ArmDeg);
        Assert.Equal(7.0, new SextantSight(7).BringDown(double.NaN, 0).ArmDeg);
    }

    [Fact]
    public void Twelve_Notches_Of_The_Drum_Are_One_Degree()
        => Assert.Equal(1.0, default(SextantSight).TurnDrum(12).ArmDeg, 9);

    [Fact]
    public void Mirror_Never_Looks_Over_The_Zenith_Or_Below_The_Direct_Line()
    {
        Assert.Equal(SextantSight.HighestMirrorDeg, new SextantSight(80).MirrorAltitudeDeg(45));
        Assert.Equal(89.14, new SextantSight(10).MirrorAltitudeDeg(89.14));
    }

    [Theory]
    [InlineData(-89.0)]
    [InlineData(0.0)]
    [InlineData(63.5)]
    public void Camera_Pitch_And_Altitude_Are_Inverse(double altitude)
        => Assert.Equal(altitude, SkyBodyModel.GetCameraAltitudeDeg(SkyBodyModel.GetCameraPitchRadians(altitude)), 9);

    [Fact]
    public void Raising_The_Sextant_Zeroes_The_Arm_And_Holding_It_Does_Not()
    {
        SextantReadingState.Reset();
        SextantReadingState.Begin();
        SextantReadingState.MoveArm(new SextantSight(30));
        SextantReadingState.Begin();
        Assert.Equal(30.0, SextantReadingState.Sight.ArmDeg);

        SextantReadingState.End();
        SextantReadingState.Begin();
        Assert.Equal(0.0, SextantReadingState.Sight.ArmDeg);
        SextantReadingState.Reset();
    }

    [Fact]
    public void Direct_Frames_Serve_The_Mirror_Only_While_The_Arm_Is_At_Zero()
    {
        SextantReadingState.Reset();
        SextantReadingState.Begin();
        SextantReadingState.ShowFrame(sighting: true, mirror: false);
        Assert.True(SextantReadingState.ShowsMirror);

        SextantReadingState.MoveArm(new SextantSight(30));
        Assert.False(SextantReadingState.ShowsMirror);
        SextantReadingState.ShowFrame(sighting: true, mirror: true);
        Assert.True(SextantReadingState.ShowsMirror);
        SextantReadingState.Reset();
    }

    [Fact]
    public void The_Scope_Magnifies_Only_While_Sighting()
    {
        SextantReadingState.Reset();
        TelescopeScopeState.End();
        Assert.Equal(1f, TelescopeZoomHooks.AdjustFov(1f));

        SextantReadingState.ShowFrame(sighting: true, mirror: false);
        Assert.Equal(SextantSight.Field, TelescopeZoomHooks.AdjustFov(1f));

        SextantReadingState.End();
        Assert.Equal(1f, TelescopeZoomHooks.AdjustFov(1f));
    }

    [Fact]
    public void Shades_Cycle_Back_To_Clear_And_Every_One_Dims()
    {
        var shade = SextantShade.Clear;
        for (var i = 0; i < 3; i++)
        {
            shade = SextantShades.Next(shade);
            var (red, green, blue) = SextantShades.Transmission(shade);
            Assert.True(red + green + blue < 1f);
        }

        Assert.Equal(SextantShade.Clear, SextantShades.Next(shade));
    }
}
