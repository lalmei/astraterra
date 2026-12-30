namespace AstraTerra.Astronomy;

/// <summary>
/// The server's word on the air in front of the sky for this session. On until the server says
/// otherwise, so a server without the setting keeps the look its clients already have.
/// </summary>
public static class SkyAtmospherePolicy
{
    public static bool ServerEnabled { get; set; } = true;

    public static void Reset() => ServerEnabled = true;
}
