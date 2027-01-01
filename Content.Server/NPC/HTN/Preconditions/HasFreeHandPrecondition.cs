using Content.Server.Hands.Systems;
using Content.Shared.Hands.Components;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if the NPC has any empty hand.
public sealed partial class HasFreeHandPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        return _entManager.TryGetComponent<HandsComponent>(owner, out var hands) &&
               _entManager.System<HandsSystem>().TryGetEmptyHand((owner, hands), out _);
    }
}
