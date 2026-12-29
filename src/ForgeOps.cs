using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CharForge;

/// <summary>
/// 拆字 / 拼字 的实际操作。
/// 战斗中材料/产物走玩家手牌（PileType.Hand），战斗外走牌组（PileType.Deck）。
/// </summary>
public static class ForgeOps
{
    private static string SafeTitleOf(CardModel card)
    {
        try { return card.Title ?? ""; } catch { return ""; }
    }

    /// <summary>是否正在战斗中（战斗中炼字用手牌）。</summary>
    public static bool InCombat => CombatManager.Instance != null && CombatManager.Instance.IsInProgress;

    /// <summary>当前炼字使用的牌堆类型：战斗中 = 手牌，战斗外 = 牌组。</summary>
    public static PileType WorkingPile(Player player) => InCombat ? PileType.Hand : PileType.Deck;

    /// <summary>是否处于战斗且仍可往手牌/牌堆加牌（避免在结束瞬间操作）。</summary>
    public static bool CanForge(Player player)
    {
        try
        {
            if (player == null) return false;
            if (InCombat) return CombatManager.Instance != null && !CombatManager.Instance.IsEnding;
            return player.RunState is { } rs && ErrorIfNoRun(rs);
        }
        catch
        {
            return false;
        }
    }

    private static bool ErrorIfNoRun(IRunState rs)
    {
        try { return rs.Players != null && rs.Players.Count > 0; } catch { return false; }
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

    /// <summary>当前炼字材料：战斗中 = 玩家手牌，战斗外 = 牌组。</summary>
    public static List<CardModel> WorkingCards(Player player)
    {
        return InCombat ? HandCards(player) : DeckCards(player);
    }

    public static List<CardModel> HandCards(Player player)
    {
        var list = new List<CardModel>();
        try
        {
            if (player?.PlayerCombatState != null)
                foreach (var c in player.PlayerCombatState.Hand.Cards) list.Add(c);
        }
        catch (Exception e)
        {
            Log.Error("读取手牌失败：" + e);
        }
        return list;
    }

    /// <summary>自动提示：用当前材料里全部字形卡能拼出的牌（不要求玩家先选字）。</summary>
    public static List<ForgeCandidate> AutoHints(Player player)
    {
        try
        {
            var glyphs = new List<char>();
            var plus = 0;
            foreach (var c in WorkingCards(player))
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
        foreach (var c in WorkingCards(player))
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

    // ---------- 产物：加字形卡 / 目标牌 ----------

    private static bool CanAddToCombat(CardModel card)
    {
        try
        {
            if (InCombat && card is not ScratchCard) return card.CanBeGeneratedInCombat;
        }
        catch
        {
            return false;
        }
        return true;
    }

    /// <summary>生成一张字形卡并放进当前容器（战斗中 = 手牌，战斗外 = 牌组）。</summary>
    public static async Task<CardModel> AddScratch(Player player, char glyph) => await AddScratch(player, glyph.ToString());

    public static async Task<CardModel> AddScratch(Player player, string glyph)
    {
        var canonical = ModelDb.Card<ScratchCard>();
        var created = player.RunState.CreateCard(canonical, player);
        if (created is ScratchCard sc) sc.Glyph = glyph;
        await AddToContainer(player, created);
        return created;
    }

    /// <summary>把一张刚生成的牌放进当前容器：战斗中用 AddGeneratedCardToCombat(Hand)，战斗外用 Add(Deck)。</summary>
    private static async Task AddToContainer(Player player, CardModel card)
    {
        if (InCombat)
        {
            await CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, player);
        }
        else
        {
            await CardPileCmd.Add(card, PileType.Deck, skipVisuals: true);
        }
    }

    // ---------- 手动拆解 ----------

    /// <summary>拆解当前容器里的一张牌：每个汉字变一张字形卡，每一级强化多拆一张「+」字形卡。</summary>
    public static async Task<(bool ok, string message)> DismantleAsync(Player player, CardModel card)
    {
        if (player == null) return (false, "没有进行中的游戏");
        if (card == null) return (false, "未选择卡牌");
        if (card is ScratchCard) return (false, "字形卡不能再拆");

        if (!IsInWorkingPile(card, out var pileMsg))
            return (false, "这张牌不在可操作区");

        string title;
        try { title = card.Title; } catch (Exception e) { Log.Warn("取牌名失败：" + e.Message); return (false, "取牌名失败"); }
        var glyphs = Lexicon.GlyphsOf(title);
        int upgradeLevel = 0;
        try { upgradeLevel = card.CurrentUpgradeLevel; } catch { }

        var pieces = new List<string>();
        foreach (var g in glyphs) pieces.Add(g.ToString());
        for (var i = 0; i < upgradeLevel; i++) pieces.Add("+");
        if (pieces.Count == 0) return (false, "这张牌的标题没有可拆的字");

        await RemoveFromContainer(player, new List<CardModel> { card });
        foreach (var p in pieces) await AddScratch(player, p);
        Log.Info($"拆解「{title}」→ {string.Join("", pieces)}");
        return (true, $"已拆解「{title}」→ {pieces.Count} 张");
    }

    private static bool IsInWorkingPile(CardModel card, out string message)
    {
        message = "";
        bool inCombat;
        try { inCombat = InCombat; } catch { inCombat = false; }
        var want = inCombat ? PileType.Hand : PileType.Deck;
        try
        {
            if (card.Pile == null) { message = "这张牌不在牌堆里"; return false; }
            if (card.Pile.Type != want) { message = inCombat ? "这张牌不在手牌里" : "这张牌不在牌组里"; return false; }
            return true;
        }
        catch (Exception e)
        {
            message = e.Message;
            return false;
        }
    }

    private static async Task RemoveFromContainer(Player player, IReadOnlyList<CardModel> cards)
    {
        if (cards.Count == 0) return;
        if (InCombat)
            await CardPileCmd.RemoveFromCombat(cards, skipVisuals: true);
        else
            await CardPileCmd.RemoveFromDeck(cards, showPreview: false);
    }

    // ---------- 手动拼字 ----------

    /// <summary>用选中的字形卡拼出目标牌；加号用于升级，剩余字（含溢出的加号）变回字形卡。</summary>
    public static async Task<(bool ok, string message)> ComposeAsync(Player player, ForgeCandidate? target, IReadOnlyList<CardModel> selected)
    {
        if (player == null) return (false, "没有进行中的游戏");
        if (target == null) return (false, "未选择目标牌");
        if (selected == null || selected.Count == 0) return (false, "未选择字形卡");
        var cards = selected.ToList();
        foreach (var c in cards)
        {
            if (!IsInWorkingPile(c, out _)) return (false, "有字形卡不在可操作区");
            if (!(c is ScratchCard)) return (false, "只能用字形卡来拼");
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
        if (InCombat && !CanAddToCombat(fresh.Entry.Card)) return (false, "这张牌不能在战斗内生成");

        var maxLevel = Math.Max(0, fresh.Entry.Card.MaxUpgradeLevel);
        var level = Math.Min(plusCount, maxLevel);
        var leftoverPlus = plusCount - level;

        await RemoveFromContainer(player, cards);
        var created = player.RunState.CreateCard(fresh.Entry.Card, player);
        for (var i = 0; i < level; i++) created.UpgradeInternal();
        if (level > 0) created.FinalizeUpgradeInternal();
        await AddToContainer(player, created);
        foreach (var ch in fresh.Leftover) await AddScratch(player, ch);
        for (var i = 0; i < leftoverPlus; i++) await AddScratch(player, "+");

        var finalTitle = Lexicon.DisplayTitle(fresh.Entry.Title, level);
        Log.Info($"拼字：{string.Join("", glyphs)}{new string('+', plusCount)} → 「{finalTitle}」，剩余「{fresh.Leftover}」{new string('+', leftoverPlus)}");
        var msg = $"已合成「{finalTitle}」";
        var leftoverCount = fresh.Leftover.Length + leftoverPlus;
        if (leftoverCount > 0) msg += $" · 余 {leftoverCount} 字";
        return (true, msg);
    }

    // ---------- 辅助模式：一键执行整条路径 ----------

    /// <summary>
    /// 执行一条辅助路径：一次完成「拆解普通牌 → 消耗所需字形 → 生成目标牌（含升级）→ 余字/多余加号变回字形卡」。
    /// 不要求玩家提前手动拆牌。所有操作一次性完成。
    /// </summary>
    public static async Task<(bool ok, string message)> ExecutePlanAsync(Player player, ForgePlan plan)
    {
        if (player == null) return (false, "没有进行中的游戏");
        if (plan == null) return (false, "未选择方案");
        if (plan.Materials == null || plan.Materials.Count == 0) return (false, "方案没有材料");
        if (InCombat && CombatManager.Instance.IsEnding) return (false, "战斗即将结束");
        if (InCombat && !CanAddToCombat(plan.Target.Card)) return (false, "这张牌不能在战斗内生成");

        // 校验材料快照仍然有效（防止牌堆在方案生成后变化）
        foreach (var c in plan.Materials)
        {
            if (!IsInWorkingPile(c, out _)) return (false, "材料已变化，请刷新辅助页");
        }

        var dismantle = plan.ToDismantle;
        foreach (var c in dismantle)
        {
            if (c is ScratchCard) return (false, "方案里的拆解材料不合法");
        }

        // 验证：所有材料的字能满足目标需求 + 升级消耗
        var have = new Dictionary<char, int>();
        var havePlus = 0;
        foreach (var c in plan.Materials)
        {
            var t = SafeTitleOf(c);
            foreach (var ch in Lexicon.GlyphsOf(t)) { have.TryGetValue(ch, out var n); have[ch] = n + 1; }
            havePlus += Lexicon.CountPlus(t);
        }
        foreach (var kv in plan.Target.Need)
        {
            if (!have.TryGetValue(kv.Key, out var n) || n < kv.Value) return (false, "材料已不足，请刷新辅助页");
        }
        if (plan.Upgrade > 0 && havePlus < plan.Upgrade) return (false, "加号不足，请刷新辅助页");

        // 1) 移除所有材料（普通牌与字形卡）
        await RemoveFromContainer(player, plan.Materials);

        // 2) 余字：拆解出来的字超出目标需求的部分 + 多余「+」→ 直接变回字形卡
        var leftover = new Dictionary<char, int>(plan.Leftover);
        foreach (var kv in leftover)
        {
            if (kv.Key == '+')
            {
                for (int i = 0; i < kv.Value; i++) await AddScratch(player, "+");
            }
            else
            {
                for (int i = 0; i < kv.Value; i++) await AddScratch(player, kv.Key.ToString());
            }
        }

        // 3) 生成目标牌（带强化）
        var created = player.RunState.CreateCard(plan.Target.Card, player);
        var level = Math.Min(plan.Upgrade, Math.Max(0, created.MaxUpgradeLevel));
        for (var i = 0; i < level; i++) created.UpgradeInternal();
        if (level > 0) created.FinalizeUpgradeInternal();
        await AddToContainer(player, created);

        var title = Lexicon.DisplayTitle(plan.Target.Title, level);
        Log.Info($"辅助炼成：拆 {dismantle.Count} 张，消耗字 {CountText(plan.Target.Need)}，生成「{title}」，余字 {CountText(plan.Leftover)}");
        var msg = $"已炼成「{title}」";
        if (dismantle.Count > 0) msg += $" · 牺牲 {dismantle.Count} 张";
        if (leftover.Count > 0) msg += " · 余字已变回字形卡";
        return (true, msg);
    }

    private static string CountText(Dictionary<char, int> d)
    {
        if (d.Count == 0) return "无";
        var sb = new System.Text.StringBuilder();
        foreach (var kv in d)
        {
            if (kv.Key == '+')
            {
                for (int i = 0; i < kv.Value; i++) sb.Append('+');
            }
            else
            {
                for (int i = 0; i < kv.Value; i++) sb.Append(kv.Key);
            }
        }
        return sb.Length == 0 ? "无" : sb.ToString();
    }
}
