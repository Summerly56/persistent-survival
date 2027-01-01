using Content.Server.Hands.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Inventory;
using Content.Shared.PowerCell.Components;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server.NPC;

// Shared helpers for NPC gun reloading, used by utility scoring and ReloadGunOperator.
public static class NPCReloadHelper
{
    // Tries to find a gun carried by the NPC that can be reloaded with the given ammo.
    // slotId is null when the gun loads ammo directly (ballistic provider).
    public static bool TryGetReloadTarget(
        EntityUid owner,
        EntityUid ammo,
        IEntityManager entManager,
        HandsSystem hands,
        ItemSlotsSystem slots,
        SharedGunSystem gunSystem,
        out EntityUid gunUid,
        out string? slotId)
    {
        gunUid = EntityUid.Invalid;
        slotId = null;

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (held == ammo || !entManager.HasComponent<GunComponent>(held))
                continue;

            if (TryGetReloadTargetForGun(held, ammo, owner, entManager, slots, gunSystem, out slotId))
            {
                gunUid = held;
                return true;
            }
        }

        // The NPC itself may be the gun (e.g. innate weapons or turrets).
        if (entManager.HasComponent<GunComponent>(owner) &&
            TryGetReloadTargetForGun(owner, ammo, owner, entManager, slots, gunSystem, out slotId))
        {
            gunUid = owner;
            return true;
        }

        return false;
    }

    // Tries to find ammo already held by the NPC that can reload one of their guns.
    public static bool TryGetHeldReload(
        EntityUid owner,
        IEntityManager entManager,
        HandsSystem hands,
        ItemSlotsSystem slots,
        SharedGunSystem gunSystem,
        out EntityUid gunUid,
        out EntityUid ammoUid,
        out string? slotId)
    {
        gunUid = EntityUid.Invalid;
        ammoUid = EntityUid.Invalid;
        slotId = null;

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (entManager.HasComponent<GunComponent>(held))
                continue;

            if (TryGetReloadTarget(owner, held, entManager, hands, slots, gunSystem, out gunUid, out slotId))
            {
                ammoUid = held;
                return true;
            }
        }

        return false;
    }

    // Tries to find ammo in the NPC's inventory or worn storage that can reload one of their guns.
    public static bool TryGetStorageReload(
        EntityUid owner,
        IEntityManager entManager,
        HandsSystem hands,
        ItemSlotsSystem slots,
        SharedGunSystem gunSystem,
        InventorySystem inventory,
        out EntityUid gunUid,
        out EntityUid ammoUid,
        out string? slotId)
    {
        gunUid = EntityUid.Invalid;
        ammoUid = EntityUid.Invalid;
        slotId = null;

        foreach (var item in inventory.GetHandOrInventoryEntities(owner))
        {
            if (TryGetStorageReloadFromItem(item,
                    owner,
                    entManager,
                    hands,
                    slots,
                    gunSystem,
                    out gunUid,
                    out ammoUid,
                    out slotId))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetStorageReloadFromItem(
        EntityUid item,
        EntityUid owner,
        IEntityManager entManager,
        HandsSystem hands,
        ItemSlotsSystem slots,
        SharedGunSystem gunSystem,
        out EntityUid gunUid,
        out EntityUid ammoUid,
        out string? slotId)
    {
        gunUid = EntityUid.Invalid;
        ammoUid = EntityUid.Invalid;
        slotId = null;

        // Look inside bags, belts and other storage items, including nested storage.
        if (entManager.TryGetComponent<StorageComponent>(item, out var storage))
        {
            foreach (var contained in storage.Container.ContainedEntities)
            {
                if (TryGetStorageReloadFromItem(contained,
                        owner,
                        entManager,
                        hands,
                        slots,
                        gunSystem,
                        out gunUid,
                        out ammoUid,
                        out slotId))
                {
                    return true;
                }
            }

            return false;
        }

        if (entManager.HasComponent<GunComponent>(item))
            return false;

        if (!TryGetReloadTarget(owner, item, entManager, hands, slots, gunSystem, out gunUid, out slotId))
            return false;

        ammoUid = item;
        return true;
    }

    // Tries to find a gun in the NPC's inventory or worn storage, preferring guns that still have ammo.
    public static bool TryGetStorageGun(
        EntityUid owner,
        IEntityManager entManager,
        HandsSystem hands,
        InventorySystem inventory,
        out EntityUid gunUid)
    {
        gunUid = EntityUid.Invalid;
        var bestScore = -1f;

        foreach (var item in inventory.GetHandOrInventoryEntities(owner))
        {
            // Guns already in a hand are handled by the held-gun branch.
            if (hands.IsHolding(owner, item, out _))
                continue;

            TryGetStorageGunFromItem(item, owner, entManager, hands, ref gunUid, ref bestScore);
        }

        return gunUid.IsValid();
    }

    private static void TryGetStorageGunFromItem(
        EntityUid item,
        EntityUid owner,
        IEntityManager entManager,
        HandsSystem hands,
        ref EntityUid gunUid,
        ref float bestScore)
    {
        if (entManager.HasComponent<GunComponent>(item))
        {
            var ev = new GetAmmoCountEvent();
            entManager.EventBus.RaiseLocalEvent(item, ref ev);
            var score = ev.Capacity > 0 ? Math.Clamp(ev.Count / (float) ev.Capacity, 0f, 1f) : 0f;

            if (score > bestScore)
            {
                bestScore = score;
                gunUid = item;
            }

            return;
        }

        if (!entManager.TryGetComponent<StorageComponent>(item, out var storage))
            return;

        foreach (var contained in storage.Container.ContainedEntities)
        {
            if (hands.IsHolding(owner, contained, out _))
                continue;

            TryGetStorageGunFromItem(contained, owner, entManager, hands, ref gunUid, ref bestScore);
        }
    }

    // Tries to find how the ammo can be loaded into the gun.
    // slotId is null when the gun loads ammo directly (ballistic provider).
    public static bool TryGetReloadTargetForGun(
        EntityUid gunUid,
        EntityUid ammo,
        EntityUid owner,
        IEntityManager entManager,
        ItemSlotsSystem slots,
        SharedGunSystem gunSystem,
        out string? slotId)
    {
        slotId = null;

        // Magazine fed gun. Most magazine guns use ChamberMagazineAmmoProviderComponent,
        // which is a derived component, so HasComponent alone won't match it.
        var magazineFed = entManager.HasComponent<MagazineAmmoProviderComponent>(gunUid) ||
                          entManager.HasComponent<ChamberMagazineAmmoProviderComponent>(gunUid);

        if (magazineFed &&
            slots.TryGetSlot(gunUid, SharedGunSystem.MagazineSlot, out var magSlot) &&
            slots.CanInsert(gunUid, magSlot, ammo, owner, swap: true) &&
            MagazineHasAmmo(entManager, ammo))
        {
            slotId = SharedGunSystem.MagazineSlot;
            return true;
        }

        // Power cell fed gun.
        if (entManager.TryGetComponent<PowerCellSlotComponent>(gunUid, out var cellSlotComp) &&
            !string.IsNullOrEmpty(cellSlotComp.CellSlotId) &&
            slots.TryGetSlot(gunUid, cellSlotComp.CellSlotId, out var cellSlot) &&
            slots.CanInsert(gunUid, cellSlot, ammo, owner, swap: true))
        {
            slotId = cellSlotComp.CellSlotId;
            return true;
        }

        // Ballistic gun - ammo is inserted straight into the provider's container.
        if (entManager.TryGetComponent<BallisticAmmoProviderComponent>(gunUid, out var ballistic) &&
            gunSystem.CanInsertBallistic((gunUid, ballistic), ammo))
        {
            return true;
        }

        return false;
    }

    // Checks whether a magazine still has rounds left so the NPC doesn't "reload" with an empty one.
    private static bool MagazineHasAmmo(IEntityManager entManager, EntityUid magazine)
    {
        var ev = new GetAmmoCountEvent();
        entManager.EventBus.RaiseLocalEvent(magazine, ref ev);

        // Non-provider items report no capacity at all; let the slot whitelist decide for those.
        return ev.Capacity <= 0 || ev.Count > 0;
    }
}
