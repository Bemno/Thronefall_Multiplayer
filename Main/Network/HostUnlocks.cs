using System.Collections.Generic;

namespace ThronefallMP.Network;

// Session-only set of equipment unlocked by the current MP host, per content pack. Joining clients can select these
// items in the shared loadout UI for the duration of the session without persisting anything to their save.
public static class HostUnlocks
{
    public static readonly HashSet<Equipment> Session = new();
    public static readonly HashSet<Equipment> CraaghelmSession = new();

    public static bool Contains(Equipment equipment) =>
        (Equippable.CurrentContentPack == Equippable.ContentPack.DLC_Craaghelm ? CraaghelmSession : Session)
        .Contains(equipment);

    public static void Reset()
    {
        Session.Clear();
        CraaghelmSession.Clear();
    }
}
