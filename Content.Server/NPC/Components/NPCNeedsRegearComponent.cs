namespace Content.Server.NPC.Components;

// Marks a mob whose outer clothing was stripped and should be put back on (with its helmet) once it can get up.
[RegisterComponent]
public sealed partial class NPCNeedsRegearComponent : Component
{
    // The piece of outer clothing that was removed.
    [DataField]
    public EntityUid Clothing = EntityUid.Invalid;
}
