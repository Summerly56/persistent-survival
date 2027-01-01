using Content.Server.Hands.Systems;
using Content.Shared.Weapons.Ranged.Components;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Interactions;

// Makes a gun held in any hand the active item.
public sealed partial class SelectGunOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var hands = _entManager.System<HandsSystem>();

        if (hands.TryGetActiveItem(owner, out var active) &&
            _entManager.HasComponent<GunComponent>(active.Value))
        {
            return HTNOperatorStatus.Finished;
        }

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (!_entManager.HasComponent<GunComponent>(held))
                continue;

            if (hands.TrySelect(owner, held))
                return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }
}
