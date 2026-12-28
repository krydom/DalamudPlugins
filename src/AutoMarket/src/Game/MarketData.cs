using System.Collections.Concurrent;
using AutoMarket.Core;
using Dalamud.Game.Network.Structures;

namespace AutoMarket.Game;

internal sealed class MarketData(Configuration config, DailyRoutinesMarketBoard board, IMarketSearch search, Func<long> clock,
    Func<uint> currentWorld, Func<ISet<ulong>> ownRetainers,
    Action<string>? diagnostic = null, Func<DateTimeOffset>? utcNow = null) : IDisposable
{
    private readonly Func<DateTimeOffset> timestamp = utcNow ?? (() => DateTimeOffset.UtcNow);
    private sealed record RequestStamp(uint ItemId, uint WorldId, long Started);
    private readonly ConcurrentQueue<(RequestStamp Request, SaleHistory[] Rows)> incoming = new();
    private readonly ConcurrentQueue<RequestStamp> offerings = new();
    private readonly Dictionary<(uint WorldId, uint ItemId), MarketSnapshot> cache = [];
    private volatile RequestStamp? pending;
    private uint lastQueryWorld;
    private long nextRequest;
    private int attempts;
    private bool historyReceived;
    private bool offeringsReceived;
    private bool disposed;
    private MarketSearchState? baseline;
    private MarketSearchState? observed;
    private long observedSince;
    private SaleHistory[] history = [];
    public int CacheCount
    {
        get { var world = currentWorld(); return cache.Keys.Count(x => x.WorldId == world); }
    }
    public uint Pending => pending?.ItemId ?? 0;
    public bool CanPreviewInDailyRoutines => config.OpenDailyRoutinesMarketBoard && board.Available;
    public void OpenBoard() { if (config.OpenDailyRoutinesMarketBoard) board.Open(); }
    public bool NeedsBoardSearch(uint itemId) => CanPreviewInDailyRoutines &&
        (lastQueryWorld != currentWorld() || board.SelectedItemId != itemId || search.ItemId != itemId);
    public string DiagnosticSummary(ISet<ulong>? ownRetainers = null) => $"pending={Pending}, requestWorld={pending?.WorldId}, seq={search.RequestSequence}, DR={board.SelectedItemId}, events={offeringsReceived}/{historyReceived}, {Describe(search.Read(), ownRetainers)}";

    private static string Describe(MarketSearchState? state, ISet<ulong>? ownRetainers = null) => state == null ? "native=null" :
        $"item={state.ItemId}, count={state.Offers.Count}, entryCount={state.EntryCount}, complete={state.Complete}, waiting={state.WaitingForListings}, result={state.Response?.ResultCount}, error={state.Response?.ErrorCode}, rows=[{DescribeOffers(state.Offers, ownRetainers)}]";
    private static string DescribeOffers(IEnumerable<MarketOffer> offers, ISet<ulong>? ownRetainers) =>
        string.Join(';', offers.Take(10).Select(x => $"{x.ItemId}:{(x.Hq ? "HQ" : "NQ")}:{x.Price}:set={x.SellingAsSet}:own={ownRetainers?.Contains(x.RetainerId)}"));
    public void RecordQuote(ItemKey key, ISet<ulong> ownRetainers, MarketQuote? quote)
    {
        var snapshot = Get(key.Id);
        var rows = snapshot == null ? "no snapshot" : DescribeOffers(snapshot.Offers, ownRetainers);
        Trace($"AutoMarket pricing: item={key}, world={snapshot?.WorldId}, reference={quote?.Price}, source={quote?.Kind}, historyRows={snapshot?.History.Count}, rows=[{rows}]");
    }
    private void Trace(string message) { Services.Log.Debug(message); diagnostic?.Invoke(message); }

    public void Initialize()
    {
        Services.MarketBoard.HistoryReceived += OnHistory;
        Services.MarketBoard.OfferingsReceived += OnOfferings;
    }
    private void OnHistory(IMarketBoardHistory packet)
    {
        var request = pending;
        if (request == null || request.WorldId != currentWorld() || request.ItemId != packet.ItemId) return;
        incoming.Enqueue((request, packet.HistoryListings.Select(x =>
            new SaleHistory(packet.ItemId, x.IsHq, x.SalePrice, x.OnMannequin, x.PurchaseTime)).ToArray()));
    }
    private void OnOfferings(IMarketBoardCurrentOfferings packet)
    {
        var request = pending;
        if (request != null && request.WorldId == currentWorld() && packet.ItemListings.Any(x => x.ItemId == request.ItemId)) offerings.Enqueue(request);
    }
    private void ClearResponses()
    {
        history = []; historyReceived = false; offeringsReceived = false;
        baseline = null; observed = null; observedSince = 0;
        while (incoming.TryDequeue(out _)) { }
        while (offerings.TryDequeue(out _)) { }
    }
    public void Clear()
    {
        Cancel(); cache.Clear(); board.Reset(); lastQueryWorld = 0;
    }
    public void Cancel()
    {
        var request = pending;
        pending = null;
        if (request != null) search.End(request.ItemId);
        ClearResponses();
        attempts = 0;
    }
    public bool HasFresh(uint id)
    {
        var value = Get(id);
        return value != null && IsFresh(value);
    }
    private bool IsFresh(MarketSnapshot value)
    {
        var age = timestamp() - value.Received;
        return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(config.CacheMinutes);
    }
    public MarketSnapshot? Get(uint id)
    {
        var world = currentWorld();
        if (world == 0) return null;
        var value = cache.GetValueOrDefault((world, id));
        return value?.WorldId == world && value.ItemId == id ? value : null;
    }

    private uint RequireWorld()
    {
        var world = currentWorld();
        if (world != 0) return world;
        Cancel();
        throw new InvalidOperationException("未能确认当前服务器，停止使用行情");
    }
    private void RequireWorld(uint expected)
    {
        if (expected != 0 && currentWorld() == expected) return;
        Cancel();
        throw new InvalidOperationException("当前服务器已改变，停止使用原服务器行情");
    }

    public MarketQuote? Quote(ItemKey key)
    {
        var own = ownRetainers();
        if (own.Count == 0) throw new InvalidOperationException("未能读取自己的雇员列表");
        return ReadQuote(Get(key.Id), key, own);
    }

    private MarketQuote? ReadQuote(MarketSnapshot? snapshot, ItemKey key, ISet<ulong> own, bool record = true)
    {
        if (snapshot == null) return null;
        RequireWorld(snapshot.WorldId);
        var quote = PricingEngine.Quote(snapshot, key, own);
        if (record) RecordQuote(key, own, quote);
        return quote;
    }

    // Cache market evidence, never a rule decision: tax, vendor value and item
    // rules are evaluated afresh before deciding whether any sale UI is needed.
    public PriceDecision? CachedDisposition(ItemKey key, uint vendorPrice, ISet<ulong>? own = null, bool isCrystal = false)
    {
        if (Get(key.Id) is not { } snapshot || !IsFresh(snapshot)) return null;
        own ??= ownRetainers();
        if (own.Count == 0) return null;
        var quote = ReadQuote(snapshot, key, own, record: false);
        var result = PricingEngine.DecideAutomatic(config.Rule(key), 0, quote, vendorPrice, config.GetLowProfitPolicy(), isCrystal);
        if (!result.SetsPrice)
        {
            RecordQuote(key, own, quote);
            diagnostic?.Invoke($"Cached disposition: item={key}, vendorUnitPrice={vendorPrice}, action={result.Action}, reason={result.Reason}");
        }
        return result.SetsPrice ? null : result;
    }

    public IEnumerable<WorkStep> QuerySteps(uint itemId, string name, int timeoutMs, bool preview = false)
    {
        var cached = false;
        var initialized = false;
        uint queryWorld = 0;
        yield return new($"请求 {name} 的本服行情", () =>
        {
            if (!initialized)
            {
                queryWorld = RequireWorld();
                // Pricing does not require DR to display this item. Only an explicit
                // preview may switch its selection even when the cache is usable.
                cached = HasFresh(itemId) && (!preview || !NeedsBoardSearch(itemId));
                if (cached && preview) OpenBoard();
                initialized = true;
            }
            RequireWorld(queryWorld);
            return cached || Request(itemId);
        }, timeoutMs);
        yield return new($"等待 {name} 的本服行情（无在售时读取最近成交）", () =>
        {
            RequireWorld(queryWorld);
            if (cached)
            {
                if (HasFresh(itemId)) return true;
                if (!Request(itemId)) return false;
                cached = false;
            }
            return Finish(itemId);
        }, timeoutMs);
    }

    public bool Request(uint id)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        var world = RequireWorld();
        if (pending is { } active && active.WorldId != world) Cancel();
        if (Pending == id) return true;
        if (clock() < nextRequest) return false;
        if (!GameAccess.AtBell) throw new InvalidOperationException("请先打开雇员界面");
        if (!search.Available) return false;
        Cancel();
        Send(id, world, config.OpenDailyRoutinesMarketBoard);
        return true;
    }
    private void Send(uint id, uint world, bool selectBoard)
    {
        RequireWorld(world);
        pending = null;
        ClearResponses();
        search.Prepare(id);
        baseline = search.Read();
        pending = new(id, world, clock());
        lastQueryWorld = world;
        attempts++;
        nextRequest = clock() + config.SearchIntervalMs;
        var sequence = search.RequestSequence;
        var selected = selectBoard && board.Search(id);
        // DR's bool acknowledges item selection, not a successful server request. Give it
        // time to respond before retrying natively; never issue two searches in one tick.
        // A failing IPC may already have sent a request, observable via the request counter.
        if (!selected && sequence == search.RequestSequence)
        {
            if (search.ItemId != id) { search.Prepare(id); baseline = search.Read(); }
            var sent = search.Request();
            Trace($"AutoMarket native request: item={id}, sent={sent}");
        }
        Trace($"AutoMarket market query: item={id}, world={world}, attempt={attempts}, DR selected={selected}, current={search.ItemId}, baseline={Describe(baseline)}");
    }
    public bool Finish(uint id)
    {
        var request = pending;
        if (request == null || request.ItemId != id) return false;
        RequireWorld(request.WorldId);
        if (!GameAccess.AtBell) throw new InvalidOperationException("已离开雇员界面");
        while (incoming.TryDequeue(out var packet))
            if (ReferenceEquals(packet.Request, request)) { history = packet.Rows; historyReceived = true; }
        while (offerings.TryDequeue(out var packet))
            if (ReferenceEquals(packet, request)) offeringsReceived = true;

        var state = search.Read();
        var elapsed = clock() - request.Started;
        // DR reads this same native list. Dalamud notifications may be absent even
        // when it is populated, so accept rows changed since Prepare and stable across
        // polls. Never accept an unchanged previous list, another item, or partial rows.
        var freshNative = state?.ItemId == id && state.Offers.Count > 0 && state.Complete &&
            baseline != null && !state.Offers.SequenceEqual(baseline.Offers);
        if (!freshNative) observed = null;
        else if (!SameListings(state!, observed)) { observed = state; observedSince = clock(); }
        var nativeReady = freshNative && clock() - observedSince >= 200;
        // History can arrive before listings. Only the native server result can prove
        // a zero-offer response; an empty cleared list or history alone cannot do so.
        var listingsReady = state?.ItemId == id && state.Complete && elapsed >= 500 &&
            (state.Offers.Count == 0 ? state.ConfirmedEmpty : offeringsReceived || nativeReady);
        var waitingForHistory = false;
        if (listingsReady)
        {
            var own = ownRetainers();
            if (own.Count == 0) throw new InvalidOperationException("未能读取自己的雇员列表");
            // Existing listings can leave only our own offers in the response. Use
            // the same filter as pricing before deciding whether history is needed.
            waitingForHistory = PricingEngine.LowestOffer(state!.Offers, id, own) == 0 && !historyReceived;
            if (!waitingForHistory)
            {
                RequireWorld(request.WorldId);
                cache[(request.WorldId, id)] = new(id, timestamp(), state.Offers, history, request.WorldId);
                Trace($"AutoMarket market query complete: item={id}, world={request.WorldId}, rows={state.Offers.Count}, historyRows={history.Length}, offerings={offeringsReceived}, native={nativeReady}, result={state.Response?.ResultCount}, error={state.Response?.ErrorCode}");
                pending = null;
                return true;
            }
        }

        var switched = state != null && state.ItemId != id;
        var retryAfter = switched ? config.SearchIntervalMs : Math.Max(config.SearchIntervalMs, 5000);
        // A response arriving at the retry boundary still gets its short stability
        // window; otherwise retrying would erase the very rows we are about to use.
        if (!listingsReady && freshNative && elapsed < retryAfter + 500) return false;
        if (elapsed < retryAfter || clock() < nextRequest || !search.Available) return false;
        var diagnostic = $"AutoMarket market response incomplete: item={id}, world={request.WorldId}, current={search.ItemId}, attempt={attempts}, history={historyReceived}, waitingForHistory={waitingForHistory}, offerings={offeringsReceived}, count={state?.Offers.Count}, entryCount={state?.EntryCount}, waiting={state?.WaitingForListings}, nativeChanged={freshNative}, result={state?.Response?.ResultCount}, error={state?.Response?.ErrorCode}";
        Trace(diagnostic + ", " + Describe(state));
        if (attempts >= 3)
        {
            Services.Log.Warning(diagnostic);
            if (waitingForHistory)
                throw new MarketQueryException($"物品 {id} 没有有效在售报价，且未收到本服成交历史（已重试 2 次）");
            throw new MarketQueryException($"未收到物品 {id} 的完整本服行情（已重试 2 次，当前查询 {search.ItemId}）");
        }
        // Keep the board on the requested item if another operation changed the query;
        // otherwise recover a DR selection that did not actually request local data.
        Send(id, request.WorldId, switched && config.OpenDailyRoutinesMarketBoard);
        return false;
    }
    private static bool SameListings(MarketSearchState a, MarketSearchState? b) => b != null &&
        a.ItemId == b.ItemId && a.EntryCount == b.EntryCount && a.Offers.SequenceEqual(b.Offers);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Services.MarketBoard.HistoryReceived -= OnHistory;
        Services.MarketBoard.OfferingsReceived -= OnOfferings;
        try { Clear(); }
        finally { search.Dispose(); }
    }
}
