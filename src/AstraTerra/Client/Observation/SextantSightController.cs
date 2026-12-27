using AstraTerra.Astronomy;
using AstraTerra.Items;
using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace AstraTerra.Client.Observation;

/// <summary>
/// Points the camera down one of the sextant's two sight lines each frame, and works the arm.
/// </summary>
/// <remarks>
/// The world is drawn once a frame, so the two views take turns: the camera looks straight ahead on
/// one frame and up the mirror on the next, and <c>SextantViewRenderer</c> keeps the last picture of
/// each. Only the camera is moved. The player's own pitch stays on the direct line, which is what
/// the mouse, the server and the next frame all start from.
/// </remarks>
public sealed class SextantSightController : IRenderer
{
    private readonly ICoreClientAPI api;
    private double? lastDirectAltitudeDeg;
    private bool armUnclamped;

    public SextantSightController(ICoreClientAPI api)
    {
        this.api = api;
        api.Event.RegisterRenderer(this, EnumRenderStage.Before, "AstraTerraSextantSight");
        api.Event.MouseDown += OnMouseDown;
        api.Event.MouseUp += OnMouseUp;
        api.Event.AfterActiveSlotChanged += OnActiveSlotChanged;
    }

    // Ahead of PlayerCamera, which reads the pitch at 0.03 (at 0 before Vintage Story 1.23).
    public double RenderOrder => -0.01;

    public int RenderRange => 0;

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        var player = api.World.Player;
        if (player?.Entity is not { } entity)
        {
            return;
        }

        if (!SextantReadingState.IsReading || !IsHoldingSextant(player))
        {
            if (SextantReadingState.IsSighting)
            {
                Lower(player);
            }

            return;
        }

        // The camera does not move while the game is paused, so neither may the turn-taking: the
        // next picture would be filed under the wrong sight line.
        if (api.IsGamePaused)
        {
            return;
        }

        var directAltitude = SkyBodyModel.GetCameraAltitudeDeg(entity.Pos.Pitch);
        if (armUnclamped && lastDirectAltitudeDeg is { } last)
        {
            SextantReadingState.MoveArm(SextantReadingState.Sight.BringDown(last, directAltitude));
        }

        lastDirectAltitudeDeg = directAltitude;

        // With the interface hidden nothing composes the two views, and the turns would show as flicker.
        var mirror = !api.HideGuis
            && SextantReadingState.Sight.ArmDeg > 0.0
            && !SextantReadingState.IsMirrorFrame;
        SextantReadingState.ShowFrame(sighting: true, mirror);
        player.CameraPitch = mirror
            ? (float)SkyBodyModel.GetCameraPitchRadians(SextantReadingState.Sight.MirrorAltitudeDeg(directAltitude))
            : entity.Pos.Pitch;
    }

    public void Dispose() => SextantReadingState.End();

    public void Stop()
    {
        api.Event.UnregisterRenderer(this, EnumRenderStage.Before);
        api.Event.MouseDown -= OnMouseDown;
        api.Event.MouseUp -= OnMouseUp;
        api.Event.AfterActiveSlotChanged -= OnActiveSlotChanged;
        SextantReadingState.End();
    }

    private void OnMouseDown(MouseEvent args)
    {
        if (!SextantReadingState.IsSighting || args.Handled || args.Button != EnumMouseButton.Left)
        {
            return;
        }

        armUnclamped = true;
        args.Handled = true;
    }

    private void OnMouseUp(MouseEvent args)
    {
        if (args.Button == EnumMouseButton.Left)
        {
            armUnclamped = false;
        }
    }

    // Changing slots can bypass the held item's own stop and cancel callbacks.
    private void OnActiveSlotChanged(ActiveSlotChangeEventArgs _) => Lower(api.World?.Player);

    private void Lower(IClientPlayer? player)
    {
        if (SextantReadingState.IsMirrorFrame && player?.Entity is { } entity)
        {
            player.CameraPitch = entity.Pos.Pitch;
        }

        SextantReadingState.End();
        lastDirectAltitudeDeg = null;
        armUnclamped = false;
    }

    private static bool IsHoldingSextant(IClientPlayer player)
        => player.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Collectible is ItemSextant;
}
