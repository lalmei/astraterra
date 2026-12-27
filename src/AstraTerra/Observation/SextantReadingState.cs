using AstraTerra.Config;

namespace AstraTerra.Observation;

public static class SextantReadingState
{
    public static bool IsReading { get; private set; }
    public static SkyGridMode GridMode { get; private set; } = SkyGridMode.None;
    public static SextantSight Sight { get; private set; }
    public static SextantShade Shade { get; private set; } = SextantShade.Clear;

    /// <summary>True while the eyepiece is on screen. Settled once a frame, before the camera is.</summary>
    public static bool IsSighting { get; private set; }

    /// <summary>True when this frame is being drawn along the mirrored sight line.</summary>
    public static bool IsMirrorFrame { get; private set; }

    /// <summary>True when what is drawn this frame is what the silvered half shows.</summary>
    /// <remarks>With the arm at zero both sight lines are the same one, so every frame serves both.</remarks>
    public static bool ShowsMirror => IsMirrorFrame || Sight.ArmDeg <= 0.0;

    public static float FieldMultiplier => IsSighting ? SextantSight.Field : 1f;

    /// <summary>Raising the instrument starts with the arm at zero. Holding it up leaves the arm alone.</summary>
    public static void Begin()
    {
        if (!IsReading)
        {
            Sight = default;
        }

        IsReading = true;
    }

    public static void End()
    {
        IsReading = false;
        ShowFrame(sighting: false, mirror: false);
    }

    public static void MoveArm(SextantSight sight) => Sight = sight;

    public static void ShowFrame(bool sighting, bool mirror)
    {
        IsSighting = sighting;
        IsMirrorFrame = sighting && mirror;
    }

    public static SextantShade CycleShade() => Shade = SextantShades.Next(Shade);

    public static SkyGridMode CycleGridMode()
    {
        GridMode = GridMode switch
        {
            SkyGridMode.None => SkyGridMode.Equatorial,
            SkyGridMode.Equatorial => SkyGridMode.Horizontal,
            SkyGridMode.Horizontal => SkyGridMode.Both,
            _ => SkyGridMode.None
        };

        return GridMode;
    }

    public static void Reset()
    {
        End();
        GridMode = SkyGridMode.None;
        Sight = default;
        Shade = SextantShade.Clear;
    }
}
