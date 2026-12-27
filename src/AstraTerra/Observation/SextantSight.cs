namespace AstraTerra.Observation;

/// <summary>
/// The angle between a sextant's two sight lines: straight ahead through the clear half of the
/// horizon glass, and up off the index mirror through the silvered half.
/// </summary>
/// <remarks>
/// Light reaches the eye off two mirrors, so the reflected image is upright and unreversed. It is
/// exactly what the same eye would see looking <see cref="ArmDeg"/> higher.
/// </remarks>
public readonly record struct SextantSight(double ArmDeg)
{
    /// <summary>The end of the scale. A sixth of a circle of brass reads a third of a circle of sky.</summary>
    public const double ScaleEndDeg = 120.0;

    /// <summary>Just short of the zenith, where Vintage Story's camera also stops.</summary>
    public const double HighestMirrorDeg = 89.0;

    /// <summary>What one notch of the micrometer drum moves the arm.</summary>
    public const double DrumStepDeg = 5.0 / 60.0;

    /// <summary>How close a body has to be brought to the horizon before the two are touching.</summary>
    public const double ContactDeg = 0.25;

    /// <summary>The sextant's own small telescope, as a share of the naked-eye field.</summary>
    public const float Field = 0.35f;

    /// <summary>
    /// Moves the view with the arm unclamped: the mirror stays on whatever it was showing, and the
    /// arm opens by however far the direct view came down.
    /// </summary>
    public SextantSight BringDown(double fromAltitudeDeg, double toAltitudeDeg)
        => Set(ArmDeg + fromAltitudeDeg - toAltitudeDeg);

    public SextantSight TurnDrum(int notches) => Set(ArmDeg + (notches * DrumStepDeg));

    /// <summary>Where the mirrored half looks when the clear half looks at this altitude.</summary>
    public double MirrorAltitudeDeg(double directAltitudeDeg)
        => Math.Min(directAltitudeDeg + ArmDeg, Math.Max(HighestMirrorDeg, directAltitudeDeg));

    /// <summary>Degrees the reflected body stands above the horizon line. Negative is below it.</summary>
    public double GapDeg(double bodyAltitudeDeg) => bodyAltitudeDeg - ArmDeg;

    public bool IsInContact(double bodyAltitudeDeg) => Math.Abs(GapDeg(bodyAltitudeDeg)) <= ContactDeg;

    private SextantSight Set(double armDeg)
        => double.IsFinite(armDeg) ? new SextantSight(Math.Clamp(armDeg, 0.0, ScaleEndDeg)) : this;
}
