// PZA's NarkOS in multiplayer: the registrations (code-mod API 9). Author: PZA. Licence: GPLv3 or later.
// Built against a Meitou nightly with multiplayer and loaded by PZANarkOS.Meitou.dll only where ModContext has RegisterCommand, so an older
// Meitou never touches it. It sits at the mod folder's root (multiplayer parity hashes it) and is not in meitou.json's assemblies.
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Network;
using PZA.NarkOS.Meitou;

namespace PZA.NarkOS.Net;

public static class Hook
{
    public static void Register(ModContext context)
    {
        NetRules.SeatOf = (world, command) => world.Players.SeatOf(command) is { } seat
            ? new SeatInfo(seat.Id, seat.Faction.Index, [.. seat.Selection], seat.PlayerId ?? "") : null;
        NetRules.Reply = (world, command, message) => world.Post(command, message);
        context.RegisterSnapshotExtra<NetView>("view", new ViewCodec());
        context.RegisterCommand<NarkBreach>("breach", new BreachCodec(), NetRules.Allow);
        context.RegisterCommand<NarkPlace>("place", new PlaceCodec(), NetRules.Allow);
        context.RegisterCommand<PzaAdminCommand>("admin", new AdminCodec(), NetRules.Allow);
        context.RegisterCommand<NarkNetSend>("narkonet", new NarkoNetCodec(), NetRules.Allow);
    }

    sealed class ViewCodec : ISnapshotExtraCodec<NetView>
    {
        public void Write(BinaryWriter writer, NetView extra) => extra.Write(writer);
        public NetView Read(BinaryReader reader) => NetView.Read(reader);
    }

    sealed class BreachCodec : ICommandCodec<NarkBreach>
    {
        public void Write(BinaryWriter writer, NarkBreach command) => command.Write(writer);
        public NarkBreach Read(BinaryReader reader, long tick) => NarkBreach.Read(reader, tick);
    }

    sealed class AdminCodec : ICommandCodec<PzaAdminCommand>
    {
        public void Write(BinaryWriter writer, PzaAdminCommand command) => command.Write(writer);
        public PzaAdminCommand Read(BinaryReader reader, long tick) => PzaAdminCommand.Read(reader, tick);
    }

    sealed class PlaceCodec : ICommandCodec<NarkPlace>
    {
        public void Write(BinaryWriter writer, NarkPlace command) => command.Write(writer);
        public NarkPlace Read(BinaryReader reader, long tick) => NarkPlace.Read(reader, tick);
    }

    sealed class NarkoNetCodec : ICommandCodec<NarkNetSend>
    {
        public void Write(BinaryWriter writer, NarkNetSend command) => command.Write(writer);
        public NarkNetSend Read(BinaryReader reader, long tick) => NarkNetSend.Read(reader, tick);
    }
}
