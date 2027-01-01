using Robust.Shared.GameStates;

namespace Content.Shared.NPC.Components
{
    // Added when dragged out of combat so this entity isn't dragged again for a while.
    [RegisterComponent, NetworkedComponent]
    public sealed partial class NPCRecentlyRescuedComponent : Component
    {
        [ViewVariables(VVAccess.ReadWrite), DataField("accumulator")]
        public float Accumulator = 0f;

        [ViewVariables(VVAccess.ReadWrite), DataField("removeTime")]
        public TimeSpan RemoveTime = TimeSpan.FromMinutes(1);
    }
}
