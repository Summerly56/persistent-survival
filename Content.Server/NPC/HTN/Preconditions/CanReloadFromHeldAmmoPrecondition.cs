using Content.Server.Hands.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if the NPC is holding ammo that can be loaded into one of its guns.
public sealed partial class CanReloadFromHeldAmmoPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        return NPCReloadHelper.TryGetHeldReload(
            owner,
            _entManager,
            _entManager.System<HandsSystem>(),
            _entManager.System<ItemSlotsSystem>(),
            _entManager.System<SharedGunSystem>(),
            out _,
            out _,
            out _);
    }
}
