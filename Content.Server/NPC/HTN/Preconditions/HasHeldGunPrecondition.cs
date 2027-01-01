using Content.Server.Hands.Systems;
using Content.Shared.Weapons.Ranged.Components;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if the NPC is holding a gun in any hand.
public sealed partial class HasHeldGunPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var hands = _entManager.System<HandsSystem>();

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (_entManager.HasComponent<GunComponent>(held))
                return true;
        }

        return false;
    }
}
