using System.Threading;
using System.Threading.Tasks;
using Content.Server.Hands.Systems;
using Content.Shared.Inventory;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Interactions;

// Takes a gun out of the NPC's inventory or worn storage and equips it in a hand.
public sealed partial class EquipStorageGunOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        // Don't require a free hand here: ClearActiveHandCompound runs before this task and
        // may swap hands or drop the active item during execution.
        if (!NPCReloadHelper.TryGetStorageGun(
                owner,
                _entManager,
                _entManager.System<HandsSystem>(),
                _entManager.System<InventorySystem>(),
                out _))
        {
            return (false, null);
        }

        return (true, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var hands = _entManager.System<HandsSystem>();

        if (!NPCReloadHelper.TryGetStorageGun(
                owner,
                _entManager,
                hands,
                _entManager.System<InventorySystem>(),
                out var gunUid))
        {
            return HTNOperatorStatus.Failed;
        }

        if (!hands.TryPickupAnyHand(owner, gunUid))
            return HTNOperatorStatus.Failed;

        // Make the newly equipped gun active so follow-up tasks use it.
        hands.TrySelect(owner, gunUid);

        return HTNOperatorStatus.Finished;
    }
}
