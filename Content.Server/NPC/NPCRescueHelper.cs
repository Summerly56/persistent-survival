using Content.Server.Hands.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Medical;
using Content.Shared.PowerCell;
using Content.Shared.Storage;

namespace Content.Server.NPC;

// Shared lookup helpers for NPC rescue and revival logic.
public static class NPCRescueHelper
{
    public const string EpinephrineMedipenProtoId = "EmergencyMedipen";

    // Searches the NPC's hands and carried storage for an item matching the predicate.
    // storage is the carried storage item the match was found in, or invalid if held.
    public static bool TryFindCarriedItem(
        EntityUid owner,
        IEntityManager entManager,
        Func<EntityUid, bool> predicate,
        out EntityUid found,
        out EntityUid storage)
    {
        var hands = entManager.System<HandsSystem>();

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (predicate(held))
            {
                found = held;
                storage = EntityUid.Invalid;
                return true;
            }
        }

        found = EntityUid.Invalid;
        storage = EntityUid.Invalid;

        var inventory = entManager.System<InventorySystem>();

        foreach (var item in inventory.GetHandOrInventoryEntities(owner))
        {
            if (hands.IsHolding(owner, item, out _))
                continue;

            if (TryFindInItem(item, item, entManager, predicate, out found, out storage))
                return true;
        }

        return false;
    }

    public static bool TryFindDefibrillator(EntityUid owner, IEntityManager entManager, out EntityUid defib, out EntityUid storage)
    {
        return TryFindCarriedItem(owner, entManager, item => entManager.HasComponent<DefibrillatorComponent>(item), out defib, out storage);
    }

    public static bool TryFindMedipen(
        EntityUid owner,
        IEntityManager entManager,
        InjectorSystem injector,
        string protoId,
        out EntityUid medipen,
        out EntityUid storage)
    {
        return TryFindCarriedItem(owner, entManager, item => IsUsableMedipen(item, entManager, injector, protoId), out medipen, out storage);
    }

    // Whether this NPC carries everything needed to attempt reviving a dead teammate.
    public static bool CanReviveDead(EntityUid owner, IEntityManager entManager)
    {
        if (!TryFindDefibrillator(owner, entManager, out var defib, out _))
            return false;

        if (!entManager.System<PowerCellSystem>().HasActivatableCharge(defib))
            return false;

        var injector = entManager.System<InjectorSystem>();
        return TryFindMedipen(owner, entManager, injector, EpinephrineMedipenProtoId, out _, out _);
    }

    public static bool IsUsableMedipen(EntityUid item, IEntityManager entManager, InjectorSystem injector, string protoId)
    {
        if (!entManager.TryGetComponent<MetaDataComponent>(item, out var meta) ||
            meta.EntityPrototype?.ID != protoId)
        {
            return false;
        }

        return injector.HasInjectableContents(item);
    }

    private static bool TryFindInItem(
        EntityUid item,
        EntityUid topStorage,
        IEntityManager entManager,
        Func<EntityUid, bool> predicate,
        out EntityUid found,
        out EntityUid storage)
    {
        found = EntityUid.Invalid;
        storage = EntityUid.Invalid;

        // Look inside belts, backpacks, medkits and other storage items.
        if (entManager.TryGetComponent<StorageComponent>(item, out var itemStorage))
        {
            foreach (var contained in itemStorage.Container.ContainedEntities)
            {
                if (TryFindInItem(contained, topStorage, entManager, predicate, out found, out storage))
                    return true;
            }

            return false;
        }

        if (!predicate(item))
            return false;

        found = item;
        storage = topStorage;
        return true;
    }
}
