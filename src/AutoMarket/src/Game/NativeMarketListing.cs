using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace AutoMarket.Game;

internal static class NativeMarketListing
{
    // DR's native board marks outfits using IsSellingAsSet. The separate
    // IsMannequin byte can be true for ordinary potions in the live client;
    // treating it as an exclusion flag drops valid cheapest listings.
    public static MarketOffer ToOffer(in MarketBoardListing listing) =>
        new(listing.ItemId, listing.IsHqItem, listing.UnitPrice, listing.Quantity, listing.RetainerId,
            listing.IsSellingAsSet);
}
