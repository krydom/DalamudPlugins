using AutoMarket.Core;
using AutoMarket.Game;
using Dalamud.Game.Network.Structures;

// Only external services/native memory are doubled; tests compile MarketData unchanged.
namespace Dalamud.Configuration
{
    public interface IPluginConfiguration { int Version { get; set; } }
}
namespace Dalamud.Game.Network.Structures
{
    internal interface IMarketBoardHistory { uint ItemId { get; } IReadOnlyList<HistoryListing> HistoryListings { get; } }
    internal interface IMarketBoardCurrentOfferings { IReadOnlyList<ItemListing> ItemListings { get; } }
    internal sealed record HistoryListing(bool IsHq, uint SalePrice, bool OnMannequin, DateTime PurchaseTime = default);
    internal sealed record ItemListing(uint ItemId);
    internal sealed record HistoryPacket(uint ItemId, IReadOnlyList<HistoryListing> HistoryListings) : IMarketBoardHistory;
    internal sealed record OfferingsPacket(IReadOnlyList<ItemListing> ItemListings) : IMarketBoardCurrentOfferings;
}
namespace AutoMarket.Game
{
    internal static class GameAccess { public static bool AtBell { get; set; } = true; }
}
namespace AutoMarket
{
    internal sealed class FakeMarketBoard
    {
        public event Action<IMarketBoardHistory>? HistoryReceived;
        public event Action<IMarketBoardCurrentOfferings>? OfferingsReceived;
        public int Subscribers => (HistoryReceived?.GetInvocationList().Length ?? 0) + (OfferingsReceived?.GetInvocationList().Length ?? 0);
        public void History(uint id, uint price = 900) => HistoryReceived?.Invoke(new HistoryPacket(id, [new(false, price, false)]));
        public void HistoryRows(uint id, params HistoryListing[] rows) => HistoryReceived?.Invoke(new HistoryPacket(id, rows));
        public void Offers(uint id) => OfferingsReceived?.Invoke(new OfferingsPacket([new(id)]));
    }
    internal sealed class FakeMarketSearch : IMarketSearch
    {
        public bool Available { get; set; } = true;
        public uint ItemId => State?.ItemId ?? 0;
        public int RequestSequence { get; private set; }
        public int NativeRequests { get; private set; }
        public int Disposals { get; private set; }
        public bool ClearOnPrepare { get; set; } = true;
        public List<uint> Prepared { get; } = [];
        public List<uint> Ended { get; } = [];
        public MarketSearchState? State { get; set; } = new(99, 0, true, []);
        public Func<bool> RequestResult { get; set; } = () => true;
        public void Prepare(uint id)
        {
            Prepared.Add(id);
            State = !ClearOnPrepare && State != null ? State with { ItemId = id, Response = null } : new(id, 0, State?.WaitingForListings ?? false, []);
        }
        public bool Request()
        {
            NativeRequests++;
            var sent = RequestResult();
            if (sent) RequestSequence++;
            return sent;
        }
        public void End(uint id) { if (ItemId == id) Ended.Add(id); }
        public MarketSearchState? Read() => State;
        public void Dispose() => Disposals++;
    }
    internal sealed class MarketFixture : IDisposable
    {
        public long Time { get; set; }
        public uint World { get; set; } = 100;
        public ISet<ulong> OwnRetainers { get; } = new HashSet<ulong> { 1 };
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        public Configuration Config { get; } = new();
        public FakeIpc Ipc { get; } = new();
        public FakeMarketSearch Native { get; } = new();
        public FakeMarketBoard Packets { get; } = new();
        public MarketData Data { get; }
        public MarketFixture()
        {
            GameAccess.AtBell = true;
            Config.Normalize();
            Services.PluginInterface = Ipc;
            Services.MarketBoard = Packets;
            Ipc.Search.Callback = _ => { Native.Request(); return true; };
            Data = new(Config, new DailyRoutinesMarketBoard(_ => { }), Native, () => Time, () => World, () => OwnRetainers, utcNow: () => UtcNow);
            Data.Initialize();
        }
        public void Respond(uint id, uint price = 800, bool history = true, bool waiting = true)
        {
            Native.State = new(id, 1, waiting, [new(id, false, price, 1, 90, false)]);
            Packets.Offers(id);
            if (history) Packets.History(id);
        }
        public void RespondEmpty(uint id, int errorCode = 0, bool history = true)
        {
            Native.State = new(id, 0, true, [], new(id, 0, errorCode));
            if (history && errorCode == 0) Packets.HistoryRows(id);
        }
        public void Dispose() { Data.Dispose(); GameAccess.AtBell = true; }
    }
}
