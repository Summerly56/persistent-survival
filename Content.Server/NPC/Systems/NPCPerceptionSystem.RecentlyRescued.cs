using Content.Shared.NPC.Components;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCPerceptionSystem
{
    // Tracks humanoids recently dragged out of combat by another NPC.
    private void UpdateRecentlyRescued(float frameTime)
    {
        var query = EntityQueryEnumerator<NPCRecentlyRescuedComponent>();
        while (query.MoveNext(out var uid, out var entity))
        {
            entity.Accumulator += frameTime;
            if (entity.Accumulator < entity.RemoveTime.TotalSeconds)
                continue;
            entity.Accumulator = 0;

            RemComp<NPCRecentlyRescuedComponent>(uid);
        }
    }
}
