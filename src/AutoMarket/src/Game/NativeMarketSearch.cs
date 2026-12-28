using AutoMarket.Core;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace AutoMarket.Game;

internal sealed unsafe class NativeMarketSearch : IMarketSearch
{
    private sealed class Query(uint itemId)
    {
        public uint ItemId { get; } = itemId;
        public MarketSearchResponse? Response;
    }
    private Query? query;
    private Hook<InfoProxyItemSearch.Delegates.ProcessRequestResult>? resultHook;

    public NativeMarketSearch()
    {
        try
        {
            var address = InfoProxyItemSearch.Addresses.ProcessRequestResult.Value;
            if (address == 0) throw new InvalidOperationException("ProcessRequestResult address unavailable");
            resultHook = Services.Interop.HookFromAddress<InfoProxyItemSearch.Delegates.ProcessRequestResult>(address, OnRequestResult);
            resultHook.Enable();
        }
        catch (Exception e)
        {
            resultHook?.Dispose(); resultHook = null;
            // Fresh nonempty native rows can still be used. An unconfirmed empty list
            // must time out and skip instead of being treated as a successful response.
            Services.Log.Warning(e, "AutoMarket cannot observe empty market responses; unconfirmed empty results will time out");
        }
    }

    private void OnRequestResult(InfoProxyItemSearch* info, byte resultCount, int errorCode)
    {
        var current = Volatile.Read(ref query);
        var itemId = info == null ? 0 : info->SearchItemId;
        resultHook!.Original(info, resultCount, errorCode);
        if (current == null || itemId != current.ItemId || !ReferenceEquals(current, Volatile.Read(ref query)) ||
            info == null || info != InfoProxyItemSearch.Instance() || info->SearchItemId != itemId) return;
        Volatile.Write(ref current.Response, new(itemId, resultCount, errorCode));
    }

    public bool Available => InfoProxyItemSearch.Instance() != null;
    public uint ItemId { get { var p = InfoProxyItemSearch.Instance(); return p == null ? 0 : p->SearchItemId; } }
    public int RequestSequence { get { var p = InfoProxyItemSearch.Instance(); return p == null ? -1 : (p->CurrentRequestId << 8) | p->NextRequestId; } }

    public void Prepare(uint itemId)
    {
        Volatile.Write(ref query, null);
        var p = InfoProxyItemSearch.Instance();
        if (p == null) return;
        // Like DR, end the previous request first. WaitingForListings is not a reliable
        // idle/completion signal and must not block subsequent requests.
        p->EndRequest();
        p->ClearListData();
        p->SearchItemId = itemId;
        Volatile.Write(ref query, new Query(itemId));
    }
    public bool Request()
    {
        var p = InfoProxyItemSearch.Instance();
        return p != null && p->RequestData();
    }
    public void End(uint itemId)
    {
        var current = Volatile.Read(ref query);
        if (current?.ItemId == itemId) Interlocked.CompareExchange(ref query, null, current);
        var p = InfoProxyItemSearch.Instance();
        if (p != null && p->SearchItemId == itemId) p->EndRequest();
    }
    public MarketSearchState? Read()
    {
        var p = InfoProxyItemSearch.Instance();
        if (p == null || p->ListingCount > p->Listings.Length) return null;
        var itemId = p->SearchItemId;
        var listingCount = p->ListingCount;
        var entryCount = p->EntryCount;
        List<MarketOffer> rows = [];
        for (var i = 0; i < listingCount; i++)
        {
            var x = p->Listings[i];
            rows.Add(NativeMarketListing.ToOffer(x));
        }
        if (p->SearchItemId != itemId || p->ListingCount != listingCount || p->EntryCount != entryCount) return null;
        var current = Volatile.Read(ref query);
        var response = current?.ItemId == itemId ? Volatile.Read(ref current.Response) : null;
        return new(itemId, entryCount, p->WaitingForListings, rows, response);
    }
    public void Dispose()
    {
        Volatile.Write(ref query, null);
        resultHook?.Dispose(); resultHook = null;
    }
}
