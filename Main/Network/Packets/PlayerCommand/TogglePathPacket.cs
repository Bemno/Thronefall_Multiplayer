using Steamworks;

namespace ThronefallMP.Network.Packets.PlayerCommand;

// Craaghelm path toggle (Dwarven Bridge and the like, paid with coins). Client -> server: a request for the state the
// client already switched to locally. Server -> clients: the authoritative state, also as the answer to a request.
public class TogglePathPacket : BasePacket
{
    public const PacketId PacketID = PacketId.TogglePath;

    public ushort PlayerID;
    public ushort Index;
    public bool Opened;
    public bool ToggledToday;

    public override PacketId TypeID => PacketID;
    public override int DeliveryMask => Constants.k_nSteamNetworkingSend_Reliable;
    public override Channel Channel => Channel.Resources;

    public override void Send(Buffer writer)
    {
        writer.Write(PlayerID);
        writer.Write(Index);
        writer.Write(Opened);
        writer.Write(ToggledToday);
    }

    public override void Receive(Buffer reader)
    {
        PlayerID = reader.ReadUInt16();
        Index = reader.ReadUInt16();
        Opened = reader.ReadBoolean();
        ToggledToday = reader.ReadBoolean();
    }
}
