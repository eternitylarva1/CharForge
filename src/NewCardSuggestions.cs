using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Entities.Players;

namespace CharForge;

public sealed record NewCardSuggestion(LexEntry Entry, int Upgrade, string Required, string Leftover, char? Missing);

/// <summary>只读地对比现有字形与永久牌组，不会拆牌、选字或合成。</summary>
public static class NewCardSuggestions
{
    public static SortedDictionary<char, int> CountGlyphs(IEnumerable<CardModel> cards)
    {
        var counts = new SortedDictionary<char, int>();
        foreach (var card in cards)
        {
            if (card is not ScratchCard scratch || scratch.Glyph.Length != 1) continue;
            var glyph = scratch.Glyph[0];
            if (glyph == '＋') glyph = '+';
            if (glyph == '+' || Lexicon.IsCjk(glyph)) counts[glyph] = counts.GetValueOrDefault(glyph) + 1;
        }
        return counts;
    }

    public static IReadOnlyList<NewCardSuggestion> ForPlayer(Player player, bool useHand, bool onlyMissingOne = false)
    {
        var deck = ForgeOps.DeckCards(player);
        return Find(CountGlyphs(useHand ? ForgeOps.HandCards(player) : deck),
            deck.Select(card => card.Id).ToHashSet(), onlyMissingOne, useHand);
    }

    public static IReadOnlyList<NewCardSuggestion> Find(IReadOnlyDictionary<char, int> inventory,
        IReadOnlySet<ModelId> ownedIds, bool onlyMissingOne = false, bool useHand = false)
    {
        var result = new List<NewCardSuggestion>();
        foreach (var entry in Lexicon.Entries)
        {
            if (ownedIds.Contains(entry.Card.Id) || (useHand && !entry.Card.CanBeGeneratedInCombat)) continue;

            var missingCount = 0;
            char? missing = null;
            foreach (var (glyph, need) in entry.Need)
            {
                var deficit = need - inventory.GetValueOrDefault(glyph);
                if (deficit <= 0) continue;
                missingCount += deficit;
                missing = glyph;
                if (missingCount > 1) break;
            }
            if (missingCount != (onlyMissingOne ? 1 : 0)) continue;

            var upgrade = Math.Clamp(inventory.GetValueOrDefault('+'), 0, Math.Max(0, entry.Card.MaxUpgradeLevel));
            var required = entry.Glyphs + new string('+', upgrade);
            // 对差一字的目标，余字按补齐缺字后拼成来计算。
            var leftover = string.Concat(inventory.OrderBy(pair => pair.Key).Select(pair => new string(pair.Key,
                Math.Max(0, pair.Value - (pair.Key == '+' ? upgrade : entry.Need.GetValueOrDefault(pair.Key))))));
            result.Add(new NewCardSuggestion(entry, upgrade, required, leftover, missing));
        }
        return result;
    }
}
