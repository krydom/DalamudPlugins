using AutoMarket.Core;

namespace AutoMarket.Game;

// Separate the native boundary so the real request/response workflow can be tested.
internal interface IMarketSearch : IDisposable
{
    bool Available { get; }
    uint ItemId { get; }
    int RequestSequence { get; }
    void Prepare(uint itemId);
    bool Request();
    void End(uint itemId);
    MarketSearchState? Read();
}

internal sealed record MarketSearchResponse(uint ItemId, int ResultCount, int ErrorCode);

internal sealed record MarketSearchState(uint ItemId, uint EntryCount, bool WaitingForListings, IReadOnlyList<MarketOffer> Offers,
    MarketSearchResponse? Response = null)
{
    // Match DR: EntryCount is not an exact offer count. The live client reports 10
    // for a short page (e.g. 4 actual rows). Up to one page, valid nonempty rows are
    // enough; for larger results wait for at least the first 10 rows. When the server
    // result supplies an actual count below, it can still reject incomplete packets.
    // Freshness is checked by MarketData. A server error is not an empty market.
    public bool Complete => Offers.All(x => x.ItemId == ItemId && x.Price > 0) &&
        (EntryCount == 0 || (EntryCount <= 10 ? Offers.Count > 0 : Offers.Count >= 10)) &&
        (Response == null || (Response.ItemId == ItemId && Response.ErrorCode == 0 &&
            (Response.ResultCount == 0 ? Offers.Count == 0 : Response.ResultCount > 0 && Offers.Count >= Math.Min(Response.ResultCount, 10))));

    public bool ConfirmedEmpty => EntryCount == 0 && Offers.Count == 0 &&
        Response is { ResultCount: 0, ErrorCode: 0 } response && response.ItemId == ItemId;
}
