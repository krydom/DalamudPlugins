using AutoMarket.Core;
using Dalamud.Configuration;

namespace AutoMarket;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 5;
    public bool ShowOverlay { get; set; } = true;
    public bool OpenDailyRoutinesMarketBoard { get; set; } = true;
    public bool AutoPriceNew { get; set; } = true;
    public bool AutoConfirmNew { get; set; } = true;
    public bool AutoVendorLowProfit { get; set; } = true;
    public int VendorProfitThreshold { get; set; } = 10;
    public int SellingTaxPercent { get; set; } = 5;
    // Retained only for compatibility with older saved configurations. Automatic prices
    // always combine both qualities, falling back to the last local sale only when
    // no eligible listing exists; these legacy switches do not change that behavior.
    public bool AllowOtherQuality { get; set; } = true;
    public bool UseHistory { get; set; }
    public bool Notify { get; set; } = true;
    public int ActionDelayMs { get; set; } = 350;
    public int SearchIntervalMs { get; set; } = 2000;
    public int TimeoutSeconds { get; set; } = 30;
    public int CacheMinutes { get; set; } = 10;
    public ListingSort Sort { get; set; } = ListingSort.EquipmentSet;
    public bool SortNativeListings { get; set; } = true;
    public HashSet<ulong> ExcludedRetainers { get; set; } = [];
    public Dictionary<string, ItemRule> Rules { get; set; } = [];
    public ItemRule Rule(ItemKey key) => Rules.GetValueOrDefault(key.ToString()) ?? Rules[new ItemKey(0, key.Hq).ToString()];
    public LowProfitPolicy? GetLowProfitPolicy() => AutoVendorLowProfit ? new(VendorProfitThreshold, SellingTaxPercent) : null;
    public void Normalize()
    {
        if (Version < 2)
        {
            // Migrate the previous default once, preserving any custom interval.
            if (SearchIntervalMs == 3000) SearchIntervalMs = 2000;
            Version = 2;
        }
        if (Version < 3)
        {
            // Enable the requested automatic confirmation once; later user changes persist.
            AutoConfirmNew = true;
            Version = 3;
        }
        // Persist the new default fields once, without resetting later user choices.
        if (Version < 4) Version = 4;
        if (Version < 5)
        {
            if (Sort == ListingSort.Slot) Sort = ListingSort.EquipmentSet;
            Version = 5;
        }
        if (!Enum.IsDefined(Sort)) Sort = ListingSort.EquipmentSet;
        VendorProfitThreshold = Math.Clamp(VendorProfitThreshold, 0, 999_999_999);
        SellingTaxPercent = Math.Clamp(SellingTaxPercent, 0, 5);
        ActionDelayMs = Math.Clamp(ActionDelayMs, 200, 5000);
        SearchIntervalMs = Math.Clamp(SearchIntervalMs, 1500, 15000);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 10, 120);
        CacheMinutes = Math.Clamp(CacheMinutes, 0, 60);
        Rules ??= [];
        Rules = Rules.Values.Where(x => x != null).GroupBy(x => x.Key.ToString()).ToDictionary(x => x.Key, x => x.Last());
        foreach (var hq in new[] { false, true })
        {
            var key = new ItemKey(0, hq).ToString();
            Rules.TryAdd(key, new ItemRule { Hq = hq, Name = "通用规则" });
        }
        foreach (var r in Rules.Values) r.Normalize();
        ExcludedRetainers ??= [];
    }
}
