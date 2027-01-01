using Content.Server.Hands.Systems;
using Content.Shared.Inventory;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if the NPC has a gun in its inventory or worn storage that isn't in a hand.
public sealed partial class HasStorageGunPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        return NPCReloadHelper.TryGetStorageGun(
            owner,
            _entManager,
            _entManager.System<HandsSystem>(),
            _entManager.System<InventorySystem>(),
            out _);
    }
}
