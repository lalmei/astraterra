using AstraTerra.Observation;
using Vintagestory.API.Client;

namespace AstraTerra.Client.Zoom;

public static class TelescopeZoomHooks
{
    private static EnumCameraMode? previousMode;
    public static ICoreClientAPI? Api { get; private set; }

    public static void Initialize(ICoreClientAPI api)
    {
        Api = api;
    }

    public static void Reset()
    {
        previousMode = null;
        Api = null;
    }

    public static float AdjustFov(float fov)
    {
        return fov * (TelescopeScopeState.IsScoped ? TelescopeScopeState.GetFovMultiplier() : SextantReadingState.FieldMultiplier);
    }

    public static EnumCameraMode AdjustCameraMode(EnumCameraMode mode)
    {
        if (TelescopeScopeState.IsScoped || SextantReadingState.IsSighting)
        {
            previousMode ??= mode;
            return EnumCameraMode.FirstPerson;
        }

        var restored = previousMode ?? mode;
        previousMode = null;
        return restored;
    }
}
