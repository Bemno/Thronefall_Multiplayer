using System.Collections.Generic;

namespace ThronefallMP.Network.Packets.Game;

// Server -> client: the host's unlocked equipment, per content pack (Craaghelm has its own progression, so the base
// game's unlocks must not open its items). The client uses this purely to make items selectable in the shared loadout
// UI for the current session; nothing is persisted to the joining player's save.
public class HostUnlocksPacket : BasePacket
{
    public const PacketId PacketID = PacketId.HostUnlocks;

    public List<Equipment> Unlocks = new();
    public List<Equipment> CraaghelmUnlocks = new();

    public override PacketId TypeID => PacketID;
    public override Channel Channel => Channel.Game;

    public override void Send(Buffer writer)
    {
        Write(writer, Unlocks);
        Write(writer, CraaghelmUnlocks);
    }

    public override void Receive(Buffer reader)
    {
        Read(reader, Unlocks);
        Read(reader, CraaghelmUnlocks);
    }

    private static void Write(Buffer writer, List<Equipment> list)
    {
        writer.Write((byte)list.Count);
        foreach (var unlock in list)
        {
            writer.Write(unlock);
        }
    }

    private static void Read(Buffer reader, List<Equipment> list)
    {
        var count = reader.ReadByte();
        list.Clear();
        for (var i = 0; i < count; ++i)
        {
            list.Add(reader.ReadEquipment());
        }
    }
}
