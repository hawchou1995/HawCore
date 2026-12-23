namespace HawChow.EquipmentTimers.Timers;

// Which native source owns the ItemEquippable behind one HUD row, decided from facts only.
//
// Verified against the installed Test-profile interop (Modules-ASM metadata + a compiling consumer):
//   * PlayerBackpackManager.TryGetItem(SNet_Player player, InventorySlot slot, out BackpackItem bpItem)
//     is a static method of the backpack global manager and is the per-slot item lookup;
//   * BackpackItem exposes Instance : Item and IsLoaded : bool - an item that is not loaded yet has no
//     usable instance;
//   * Item exposes ItemDataBlock, and GameData.ItemDataBlock.inventorySlot is the slot that block was
//     authored for, which is what proves the instance really belongs to the row we asked about;
//   * FirstPersonItemHolder.m_meleeWeapon is the live melee weapon object, wielded or not.
// PlayerInventoryBase itself only exposes WieldedItem/WieldedSlot, so the wielded slot is no longer a
// special case: every gear row asks the backpack for its own slot.
public enum SlotItemVerdict
{
    // Nothing trustworthy for this row: detach it and draw no label. The overlay never fabricates a
    // READY/RELOAD state for an item it cannot read.
    Detach = 0,

    // bpItem.Instance is a live ItemEquippable whose ItemDataBlock.inventorySlot is this row's slot.
    BindBackpack,

    // Melee only: the backpack instance is missing or is not a gear item, so the row uses the verified
    // first-person holder route (m_meleeWeapon). This fallback is the documented boundary: it exists
    // because the melee weapon object is always present, and its behaviour on an unwielded melee is the
    // one path that still needs an in-game measurement.
    BindHolderMelee
}

public static class SlotItemRules
{
    // Pure decision: every argument is a fact the caller read this frame.
    //   isMeleeSlot       - the HUD row is GearMelee
    //   ownerAlive        - PlayerAgent.Owner (SNet_Player) is non-null
    //   tryGetSucceeded   - PlayerBackpackManager.TryGetItem returned true
    //   backpackLoaded    - bpItem != null && bpItem.IsLoaded
    //   instanceAlive     - bpItem.Instance is a live object with a usable pointer
    //   instanceIsGear    - bpItem.Instance.TryCast<ItemEquippable>() != null
    //   slotMatches       - item.ItemDataBlock != null && item.ItemDataBlock.inventorySlot == row.Slot
    //   holderMeleeAlive  - FPItemHolder.m_meleeWeapon is alive (melee fallback source)
    public static SlotItemVerdict Decide(
        bool isMeleeSlot,
        bool ownerAlive,
        bool tryGetSucceeded,
        bool backpackLoaded,
        bool instanceAlive,
        bool instanceIsGear,
        bool slotMatches,
        bool holderMeleeAlive)
    {
        if (ownerAlive && tryGetSucceeded && backpackLoaded && instanceAlive && instanceIsGear && slotMatches)
            return SlotItemVerdict.BindBackpack;

        // The identity check above is not optional: an instance whose ItemDataBlock belongs to another
        // slot must never be painted on this row, even when the backpack entry otherwise looks healthy.
        // Only the melee slot has a second source; every other slot detaches and draws no label.
        return isMeleeSlot ? MeleeFallback(holderMeleeAlive) : SlotItemVerdict.Detach;
    }

    private static SlotItemVerdict MeleeFallback(bool holderMeleeAlive)
    {
        return holderMeleeAlive ? SlotItemVerdict.BindHolderMelee : SlotItemVerdict.Detach;
    }
}
