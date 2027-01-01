using Content.Server.Hands.Systems;
using Content.Shared.Hands.Components;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Interactions;


/// <summary>
/// Swaps to any free hand.
/// </summary>
public sealed partial class SwapToFreeHandOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        if (!blackboard.TryGetValue<List<string>>(NPCBlackboard.FreeHands, out var hands, _entManager) ||
            !_entManager.TryGetComponent<HandsComponent>(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner), out _) ||
            hands.Count == 0)
        {
            return (false, null);
        }

        var activeHand = blackboard.GetValueOrDefault<string>(NPCBlackboard.ActiveHand, _entManager);
        var selectedHand = hands[0];

        // Prefer a free hand that isn't already active so the swap actually changes hands.
        foreach (var hand in hands)
        {
            if (hand != activeHand)
            {
                selectedHand = hand;
                break;
            }
        }

        return (true, new Dictionary<string, object>()
        {
            {
                NPCBlackboard.ActiveHand, selectedHand
            },
            {
                NPCBlackboard.ActiveHandFree, true
            },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        // TODO: Need interaction cooldown
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var handSystem = _entManager.System<HandsSystem>();

        if (!blackboard.TryGetValue<string>(NPCBlackboard.ActiveHand, out var hand, _entManager))
        {
            return HTNOperatorStatus.Failed;
        }

        // TrySetActiveHand returns false if the hand is already active so check that first.
        if (handSystem.GetActiveHand(owner) == hand || handSystem.TrySetActiveHand(owner, hand))
        {
            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        ClearActiveHand(blackboard);
    }

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        base.PlanShutdown(blackboard);
        ClearActiveHand(blackboard);
    }

    private static void ClearActiveHand(NPCBlackboard blackboard)
    {
        // Clear the overrides so the dynamic defaults reflect the actual hands again.
        blackboard.Remove<string>(NPCBlackboard.ActiveHand);
        blackboard.Remove<bool>(NPCBlackboard.ActiveHandFree);
    }
}
