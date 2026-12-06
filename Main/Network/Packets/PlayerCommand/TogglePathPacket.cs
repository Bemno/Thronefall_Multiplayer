using Steamworks;

namespace ThronefallMP.Network.Packets.PlayerCommand;

// Craaghelm path toggle (Dwarven Bridge and the like, paid with coins). A client sends it to the server, which charges
// the shared gold and rebroadcasts the resulting state to everyone; the server's own toggles are broadcast directly.
public class TogglePathPacket : BasePacket
{
    public const PacketId PacketID = PacketId.TogglePath;

    public ushort PlayerID;
    public ushort Index;
    public bool Opened;

    public override PacketId TypeID => PacketID;
    public override int DeliveryMask => Constants.k_nSteamNetworkingSend_Reliable;
    public override Channel Channel => Channel.Resources;

    public override void Send(Buffer writer)
    {
        writer.Write(PlayerID);
        writer.Write(Index);
        writer.Write(Opened);
    }

    public override void Receive(Buffer reader)
    {
        PlayerID = reader.ReadUInt16();
        Index = reader.ReadUInt16();
        Opened = reader.ReadBoolean();
    }
}
