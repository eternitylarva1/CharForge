using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace CharForge;

/// <summary>拆字 / 拼字 的实际操作。只在战斗外调用。</summary>
public static class ForgeOps
{
    private static string SafeTitleOf(CardModel card)
    {
        try { return card.Title ?? ""; } catch { return ""; }
    }

    public static List<CardModel> DeckCards(Player player)
    {
        var list = new List<CardModel>();
        try
        {
            if (player?.Deck != null)
                foreach (var c in player.Deck.Cards) list.Add(c);
        }
        catch (Exception e)
        {
            Log.Error("读取牌组失败：" + e);
        }
        return list;
    }

    /// <summary>自动提示：用牌组里全部字形卡能拼出的牌（不要求玩家先选字）。</summary>
    public static List<ForgeCandidate> AutoHints(Player player)
    {
        try
        {
            var glyphs = new List<char>();
            var plus = 0;
            foreach (var c in DeckCards(player))
            {
                if (c is not ScratchCard) continue;
                var t = SafeTitleOf(c);
                glyphs.AddRange(Lexicon.GlyphsOf(t));
                plus += Lexicon.CountPlus(t);
            }
            if (glyphs.Count == 0) return new List<ForgeCandidate>();
            var list = Lexicon.FindTargets(glyphs);
            foreach (var cand in list)
            {
                var max = Math.Max(0, cand.Entry.Card.MaxUpgradeLevel);
                cand.Upgrade = Math.Min(plus, max);
            }
            return list;
        }
        catch (Exception e)
        {
            Log.Error("自动提示失败：" + e);
            return new List<ForgeCandidate>();
        }
    }

    /// <summary>为一条自动提示挑出所需的最少字形卡（含升级用的「+」）；凑不齐返回 null。</summary>
    public static List<CardModel>? FindGlyphCardsFor(Player player, LexEntry entry, int upgrade = 0)
    {
        var need = new Dictionary<char, int>(entry.Need);
        var picks = new List<CardModel>();
        var plusNeed = Math.Max(0, upgrade);
        foreach (var c in DeckCards(player))
        {
            if (c is not ScratchCard) continue;
            var t = SafeTitleOf(c);
            var gl = Lexicon.GlyphsOf(t);
            if (gl.Count > 0)
            {
                var g = gl[0];
                if (need.TryGetValue(g, out var n) && n > 0)
                {
                    picks.Add(c);
                    need[g] = n - 1;
                }
            }
            else if (Lexicon.CountPlus(t) > 0 && plusNeed > 0)
            {
                picks.Add(c);
                plusNeed--;
            }
        }
        foreach (var kv in need)
            if (kv.Value > 0) return null;
        if (plusNeed > 0) return null;
        return picks;
    }

    public static Task AddScratch(Player player, char glyph) => AddScratch(player, glyph.ToString());

    public static async Task AddScratch(Player player, string glyph)
    {
        var canonical = ModelDb.Card<ScratchCard>();
        var created = player.RunState.CreateCard(canonical, player);
        if (created is ScratchCard sc) sc.Glyph = glyph;
        await CardPileCmd.Add(created, PileType.Deck, skipVisuals: true);
    }

    /// <summary>拆解牌组里的一张牌：每个汉字变一张字形卡，每一级强化多拆一张「+」字形卡。</summary>
    public static async Task<(bool ok, string message)> DismantleAsync(Player player, CardModel card)
    {
        if (player == null) return (false, "没有进行中的游戏");
        if (card == null) return (false, "未选择卡牌");
        if (card is ScratchCard) return (false, "字形卡不能再拆");
        if (card.Pile == null || card.Pile.Type != PileType.Deck) return (false, "这张牌不在牌组里");
        string title;
        try { title = card.Title; } catch (Exception e) { Log.Warn("取牌名失败：" + e.Message); return (false, "取牌名失败"); }
        var glyphs = Lexicon.GlyphsOf(title);
        int upgradeLevel = 0;
        try { upgradeLevel = card.CurrentUpgradeLevel; } catch { }

        var pieces = new List<string>();
        foreach (var g in glyphs) pieces.Add(g.ToString());
        for (var i = 0; i < upgradeLevel; i++) pieces.Add("+");
        if (pieces.Count == 0) return (false, "这张牌的标题没有可拆的字");

        await CardPileCmd.RemoveFromDeck(card, showPreview: false);
        foreach (var p in pieces) await AddScratch(player, p);
        Log.Info($"拆解「{title}」→ {string.Join("", pieces)}");
        return (true, $"已拆解「{title}」→ {pieces.Count} 张");
    }

    /// <summary>用选中的字形卡拼出目标牌；加号用于升级，剩余字（含溢出的加号）变回字形卡。</summary>
    public static async Task<(bool ok, string message)> ComposeAsync(Player player, ForgeCandidate? target, IReadOnlyList<CardModel> selected)
    {
        if (player == null) return (false, "没有进行中的游戏");
        if (target == null) return (false, "未选择目标牌");
        if (selected == null || selected.Count == 0) return (false, "未选择字形卡");
        var cards = selected.ToList();
        foreach (var c in cards)
        {
            if (c.Pile == null || c.Pile.Type != PileType.Deck) return (false, "有字形卡不在牌组里");
            if (!(c is ScratchCard)) return (false, "只能用品字形卡来拼");
        }

        // 再验一次：所选字形卡确实能拼出目标（防止 UI 状态过期）
        var glyphs = new List<char>();
        var plusCount = 0;
        foreach (var c in cards)
        {
            var t = SafeTitleOf(c);
            glyphs.AddRange(Lexicon.GlyphsOf(t));
            plusCount += Lexicon.CountPlus(t);
        }
        var fresh = Lexicon.FindTargets(glyphs).FirstOrDefault(x => x.Entry.Card.Id.Equals(target.Entry.Card.Id));
        if (fresh == null) return (false, "所选字形卡已拼不出这张牌");

        var maxLevel = Math.Max(0, fresh.Entry.Card.MaxUpgradeLevel);
        var level = Math.Min(plusCount, maxLevel);
        var leftoverPlus = plusCount - level;

        await CardPileCmd.RemoveFromDeck(cards, showPreview: false);
        var created = player.RunState.CreateCard(fresh.Entry.Card, player);
        for (var i = 0; i < level; i++) created.UpgradeInternal();
        if (level > 0) created.FinalizeUpgradeInternal();
        await CardPileCmd.Add(created, PileType.Deck, skipVisuals: true);
        foreach (var ch in fresh.Leftover) await AddScratch(player, ch);
        for (var i = 0; i < leftoverPlus; i++) await AddScratch(player, "+");

        var finalTitle = Lexicon.DisplayTitle(fresh.Entry.Title, level);
        Log.Info($"拼字：{string.Join("", glyphs)}{new string('+', plusCount)} → 「{finalTitle}」，剩余「{fresh.Leftover}」{new string('+', leftoverPlus)}");
        var msg = $"已合成「{finalTitle}」";
        var leftoverCount = fresh.Leftover.Length + leftoverPlus;
        if (leftoverCount > 0) msg += $" · 余 {leftoverCount} 字";
        return (true, msg);
    }
}
