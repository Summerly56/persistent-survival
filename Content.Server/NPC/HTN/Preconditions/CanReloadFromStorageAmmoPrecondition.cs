using Content.Server.Hands.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Inventory;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if the NPC is carrying ammo in its inventory or worn storage that can load one of its guns.
public sealed partial class CanReloadFromStorageAmmoPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        return NPCReloadHelper.TryGetStorageReload(
            owner,
            _entManager,
            _entManager.System<HandsSystem>(),
            _entManager.System<ItemSlotsSystem>(),
            _entManager.System<SharedGunSystem>(),
            _entManager.System<InventorySystem>(),
            out _,
            out _,
            out _);
    }
}
