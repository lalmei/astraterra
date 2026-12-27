using AstraTerra.Observation;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace AstraTerra.Items;

public sealed class ItemSextant : Item
{
    /// <summary>Keeps the instrument out of its own view. The engine skips a held item with no model.</summary>
    public override void OnBeforeRender(
        ICoreClientAPI capi,
        ItemStack itemstack,
        EnumItemRenderTarget target,
        ref ItemRenderInfo renderinfo)
    {
        base.OnBeforeRender(capi, itemstack, target, ref renderinfo);
        if (SextantReadingState.IsSighting
            && target == EnumItemRenderTarget.HandTp
            && ReferenceEquals(itemstack, capi.World.Player?.InventoryManager?.ActiveHotbarSlot?.Itemstack))
        {
            renderinfo.ModelRef = null;
        }
    }

    public override void OnHeldInteractStart(
        ItemSlot slot,
        EntityAgent byEntity,
        BlockSelection blockSel,
        EntitySelection entitySel,
        bool firstEvent,
        ref EnumHandHandling handling)
    {
        handling = EnumHandHandling.PreventDefault;
        if (LocalObservationGate.IsLocalPlayerInteraction(byEntity))
        {
            SextantReadingState.Begin();
        }
    }

    public override bool OnHeldInteractStep(
        float secondsUsed,
        ItemSlot slot,
        EntityAgent byEntity,
        BlockSelection blockSel,
        EntitySelection entitySel)
    {
        if (LocalObservationGate.IsLocalPlayerInteraction(byEntity))
        {
            SextantReadingState.Begin();
        }
        return true;
    }

    public override void OnHeldInteractStop(
        float secondsUsed,
        ItemSlot slot,
        EntityAgent byEntity,
        BlockSelection blockSel,
        EntitySelection entitySel)
    {
        if (LocalObservationGate.IsLocalPlayerInteraction(byEntity))
        {
            SextantReadingState.End();
        }
    }

    public override bool OnHeldInteractCancel(
        float secondsUsed,
        ItemSlot slot,
        EntityAgent byEntity,
        BlockSelection blockSel,
        EntitySelection entitySel,
        EnumItemUseCancelReason cancelReason)
    {
        if (LocalObservationGate.IsLocalPlayerInteraction(byEntity))
        {
            SextantReadingState.End();
        }
        return true;
    }
}
