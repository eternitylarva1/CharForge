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
/// 拆字 / 拼字 / 辅助一键炼成的实际执行层。
/// 规则：先完成全部材料校验 → 移除材料（任何移除失败都恢复）→ 生成余字/字形卡 →
/// 生成目标牌。生成阶段失败时回滚：把已生成的字形卡、目标牌收回，复原原材料。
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

    /// <summary>
    /// 材料身份签名：实例身份 + 所在牌堆 + 牌名 + 强化等级 + 字形卡的字。
    /// 用于缓存与执行前校验，保证「移出、换位、同名多实例、强化变化」都能区分。
    /// </summary>
    public static string CardIdentity(CardModel card)
    {
        try
        {
            var title = SafeTitleOf(card);
            if (card is ScratchCard sc) title = sc.Glyph ?? title;
            int up = 0;
            try { up = card.CurrentUpgradeLevel; } catch { }
            var pile = "";
            try { pile = card.Pile?.Type.ToString() ?? "none"; } catch { }
            return "I:" + IdentityOf(card) + "|" + title + "#" + up + "|" + pile;
        }
        catch
        {
            return "I:?";
        }
    }

    /// <summary>
    /// 牌池快照签名：当前容器里实际有哪些实例、什么顺序/所在堆、是否锁定。
    /// 锁定集合按实例签名计入，因此同名同强化的两张牌也能区分。
    /// </summary>
    public static string PoolSignature(Player player, ICollection<CardModel> locked)
    {
        try
        {
            var cards = WorkingCards(player);
            var parts = new List<string>();
            foreach (var c in cards) parts.Add(CardIdentity(c));
            parts.Sort(StringComparer.Ordinal);
            var locks = new List<string>();
            if (locked != null)
                foreach (var c in locked)
                {
                    if (c == null) continue;
                    locks.Add(CardIdentity(c));
                }
            locks.Sort(StringComparer.Ordinal);
            return (InCombat ? "C:" : "O:") + WorkingPile(player) + "||" + string.Join(";", parts) + "||L:" + string.Join(";", locks);
        }
        catch
        {
            return "err";
        }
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
        var created = CreateScratch(player, glyph);
        await AddToContainer(player, created);
        return created;
    }

    /// <summary>只创建字形卡模型（不加入任何牌堆），用于批量校验与失败回滚。</summary>
    private static CardModel CreateInScope(Player player, CardModel canonical)
    {
        if (!InCombat) return player.RunState.CreateCard(canonical, player);
        var combat = player.Creature.CombatState ?? throw new InvalidOperationException("战斗已切换，请重新选牌");
        return combat.CreateCard(canonical, player);
    }

    private static CardModel CreateScratch(Player player, string glyph)
    {
        var canonical = ModelDb.Card<ScratchCard>();
        var created = CreateInScope(player, canonical);
        if (created is ScratchCard sc) sc.Glyph = glyph;
        return created;
    }

    /// <summary>把一张刚生成的牌放进当前容器：战斗中用 AddGeneratedCardToCombat(Hand)，战斗外用 Add(Deck)。</summary>
    private static async Task AddToContainer(Player player, CardModel card)
    {
        if (InCombat)
        {
            var result = await CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, player);
            if (!result.success) throw new InvalidOperationException("战斗中生成失败：" + SafeTitleOf(card));
        }
        else
        {
            var results = await CardPileCmd.Add(new[] { card }, PileType.Deck, clonedBy: null, skipVisuals: true);
            if (results.Count == 0 || !results[0].success)
                throw new InvalidOperationException("加入牌组失败：" + SafeTitleOf(card));
        }
    }

    private static CardModel CreateTarget(Player player, CardModel canonical, int level)
    {
        var created = CreateInScope(player, canonical);
        var max = Math.Max(0, created.MaxUpgradeLevel);
        var up = Math.Clamp(level, 0, max);
        for (var i = 0; i < up; i++) created.UpgradeInternal();
        if (up > 0) created.FinalizeUpgradeInternal();
        return created;
    }

    /// <summary>把一批牌安全移出当前容器：逐张记录结果，失败时把已移出的牌放回。</summary>
    private static async Task<(bool ok, List<CardModel> removed, string error)> RemoveForRollback(Player player, IReadOnlyList<CardModel> cards)
    {
        var removed = new List<CardModel>();
        try
        {
            foreach (var c in cards)
            {
                await RemoveFromContainer(player, new List<CardModel> { c });
                if (!IsCardDetachedFromWorkingPile(c, out _))
                {
                    // 移出没有生效：把已移出的放回再报错
                    await RestoreCards(player, removed);
                    return (false, new List<CardModel>(), "材料移出失败：" + SafeTitleOf(c));
                }
                removed.Add(c);
            }
            if (cards.Count > 0)
            {
                // 批量移除：手牌里可能还有联动（弃牌堆等），统一再确认一次
                var linger = cards.Where(c => !IsCardDetachedFromWorkingPile(c, out _)).ToList();
                if (linger.Count > 0)
                {
                    await RemoveFromContainer(player, linger);
                }
            }
            if (cards.Any(c => !IsCardDetachedFromWorkingPile(c, out _)))
            {
                await RestoreCards(player, removed);
                return (false, new List<CardModel>(), "材料移出失败（状态变化）");
            }
            return (true, removed, "");
        }
        catch (Exception e)
        {
            await RestoreCards(player, removed);
            return (false, new List<CardModel>(), "移除材料异常：" + e.Message);
        }
    }

    private static bool IsCardDetachedFromWorkingPile(CardModel card, out string message)
    {
        message = "";
        try
        {
            var want = InCombat ? PileType.Hand : PileType.Deck;
            if (card.Pile == null || card.Pile.Type != want) return true;
            message = "仍在原牌堆";
            return false;
        }
        catch (Exception e)
        {
            message = e.Message;
            return true;
        }
    }

    /// <summary>把已移出的牌放回当前容器（尽量用普通 Add，避免重复触发“新生成”钩子）。</summary>
    private static async Task RestoreCards(Player player, IReadOnlyList<CardModel> cards)
    {
        if (cards.Count == 0) return;
        try
        {
            if (InCombat)
            {
                foreach (var c in cards)
                {
                    try
                    {
                        await CardPileCmd.Add(c, PileType.Hand, clonedBy: null, skipVisuals: true);
                    }
                    catch (Exception e)
                    {
                        Log.Error("回滚材料失败：" + SafeTitleOf(c) + "：" + e.Message);
                    }
                }
            }
            else
            {
                foreach (var c in cards)
                {
                    try
                    {
                        await CardPileCmd.Add(c, PileType.Deck, clonedBy: null, skipVisuals: true);
                    }
                    catch (Exception e)
                    {
                        Log.Error("回滚材料失败：" + SafeTitleOf(c) + "：" + e.Message);
                    }
                }
            }
        }
        catch (Exception e)
        {
            Log.Error("回滚材料异常：" + e);
        }
    }

    /// <summary>收回刚生成的牌（不触发“失去牌”类逻辑：直接移出牌堆）。</summary>
    private static async Task DiscardGenerated(Player player, IReadOnlyList<CardModel> cards)
    {
        foreach (var c in cards)
        {
            try
            {
                if (c.Pile == null) continue;
                await RemoveFromContainer(player, new List<CardModel> { c });
                c.HasBeenRemovedFromState = true;
            }
            catch (Exception e)
            {
                Log.Error("回滚生成牌失败：" + SafeTitleOf(c) + "：" + e.Message);
            }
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
            return (false, pileMsg);
        if (InCombat && CombatManager.Instance.IsEnding) return (false, "战斗即将结束");

        string title;
        try { title = card.Title; } catch (Exception e) { Log.Warn("取牌名失败：" + e.Message); return (false, "取牌名失败"); }
        var glyphs = Lexicon.GlyphsOf(title);
        int upgradeLevel = 0;
        try { upgradeLevel = card.CurrentUpgradeLevel; } catch { }

        var pieces = new List<string>();
        foreach (var g in glyphs) pieces.Add(g.ToString());
        for (var i = 0; i < upgradeLevel; i++) pieces.Add("+");
        if (pieces.Count == 0) return (false, "这张牌的标题没有可拆的字");

        // 预先建好全部字形卡模型（失败能直接丢，不会留下半截产物）
        var generated = pieces.Select(p => CreateScratch(player, p)).ToList();
        var (ok, removed, error) = await RemoveForRollback(player, new List<CardModel> { card });
        if (!ok) return (false, error);

        var added = new List<CardModel>();
        try
        {
            foreach (var g in generated)
            {
                await AddToContainer(player, g);
                added.Add(g);
            }
        }
        catch (Exception e)
        {
            Log.Error("拆解生成失败，回滚：" + e);
            await DiscardGenerated(player, added);
            await RestoreCards(player, removed);
            return (false, "拆解失败，材料已恢复");
        }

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
        if (InCombat && CombatManager.Instance.IsEnding) return (false, "战斗即将结束");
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

        // 预建全部产物
        var generatedLeftover = new List<CardModel>();
        foreach (var ch in fresh.Leftover) generatedLeftover.Add(CreateScratch(player, ch.ToString()));
        for (var i = 0; i < leftoverPlus; i++) generatedLeftover.Add(CreateScratch(player, "+"));
        var created = CreateTarget(player, fresh.Entry.Card, level);

        var (ok, removed, error) = await RemoveForRollback(player, cards);
        if (!ok) return (false, error);

        var added = new List<CardModel>();
        try
        {
            foreach (var g in generatedLeftover)
            {
                await AddToContainer(player, g);
                added.Add(g);
            }
            await AddToContainer(player, created);
            added.Add(created);
        }
        catch (Exception e)
        {
            Log.Error("拼字生成失败，回滚：" + e);
            await DiscardGenerated(player, added);
            await RestoreCards(player, removed);
            return (false, "拼字失败，材料已恢复");
        }

        var finalTitle = Lexicon.DisplayTitle(fresh.Entry.Title, level);
        Log.Info($"拼字：{string.Join("", glyphs)}{new string('+', plusCount)} → 「{finalTitle}」，剩余「{fresh.Leftover}」{new string('+', leftoverPlus)}");
        var msg = $"已合成「{finalTitle}」";
        var leftoverCount = fresh.Leftover.Length + leftoverPlus;
        if (leftoverCount > 0) msg += $" · 余 {leftoverCount} 字";
        return (true, msg);
    }

    // ---------- 辅助模式：一键执行整条路径 ----------

    /// <summary>
    /// 执行一条辅助路径：先完整校验材料身份与数量 → 移除材料 → 生成余字/字形卡 → 生成目标牌。
    /// 每个阶段失败都会回滚到操作前的材料状态，不丢牌、不重复生成。
    /// </summary>
    public static async Task<(bool ok, string message)> ExecutePlanAsync(Player player, ForgePlan plan)
    {
        if (player == null) return (false, "没有进行中的游戏");
        if (plan == null) return (false, "未选择方案");
        if (plan.Materials == null || plan.Materials.Count == 0) return (false, "方案没有材料");
        if (!CanForge(player)) return (false, "现在不能炼字（战斗即将结束）");
        if (InCombat && !CanAddToCombat(plan.Target.Card)) return (false, "这张牌不能在战斗内生成");

        // 1) 校验：材料必须是当前容器里互不重复的实例，拆解材料必须是普通牌
        var seen = new HashSet<CardModel>();
        foreach (var c in plan.Materials)
        {
            if (c == null) return (false, "材料为空，请刷新辅助页");
            if (!seen.Add(c)) return (false, "方案里材料重复，请刷新辅助页");
            if (!IsInWorkingPile(c, out _)) return (false, "材料已变化，请刷新辅助页");
            if (plan.ToDismantle.Contains(c) && c is ScratchCard) return (false, "方案里的拆解材料不合法");
        }
        foreach (var c in plan.ToDismantle)
        {
            if (!seen.Contains(c)) return (false, "拆解材料不在方案里，请刷新辅助页");
        }

        // 2) 校验：材料字 + 加号能满足目标与升级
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
        var maxUpgrade = Math.Max(0, plan.Target.Card.MaxUpgradeLevel);
        var level = Math.Clamp(plan.Upgrade, 0, maxUpgrade);
        if (level > 0 && havePlus < level) return (false, "加号不足，请刷新辅助页");

        // 3) 重新推导实际产出：目标字从材料扣除，剩余字与多余「+」变回字形卡。
        //    不轻信 plan.Leftover：以当前材料实算为准，避免方案与材料不同步时多出/少出字形卡。
        var leftover = new Dictionary<char, int>();
        foreach (var kv in have)
        {
            if (kv.Key == '+') continue;
            var used = plan.Target.Need.TryGetValue(kv.Key, out var u) ? u : 0;
            if (kv.Value > used) leftover[kv.Key] = kv.Value - used;
        }
        var leftoverPlus = havePlus - level;
        if (leftoverPlus > 0) leftover['+'] = leftoverPlus;

        // 预建全部生成牌（失败时可直接丢弃，不留下半截）
        var preLeftover = new List<CardModel>();
        foreach (var kv in leftover)
        {
            for (var i = 0; i < kv.Value; i++) preLeftover.Add(CreateScratch(player, kv.Key.ToString()));
        }
        var target = CreateTarget(player, plan.Target.Card, level);

        // 4) 移除材料
        var (ok, removed, error) = await RemoveForRollback(player, plan.Materials.ToList());
        if (!ok) return (false, error);

        // 5) 生成余字与目标牌
        var added = new List<CardModel>();
        try
        {
            foreach (var g in preLeftover)
            {
                await AddToContainer(player, g);
                added.Add(g);
            }
            await AddToContainer(player, target);
            added.Add(target);
        }
        catch (Exception e)
        {
            Log.Error("辅助炼成生成失败，回滚：" + e);
            await DiscardGenerated(player, added);
            await RestoreCards(player, removed);
            return (false, "炼成失败，材料已恢复");
        }

        var title = Lexicon.DisplayTitle(plan.Target.Title, level);
        Log.Info($"辅助炼成：拆 {plan.ToDismantle.Count} 张，消耗字 {CountText(plan.Target.Need)}，生成「{title}」，余字 {CountText(leftover)}");
        var msg = $"已炼成「{title}」";
        if (plan.ToDismantle.Count > 0) msg += $" · 牺牲 {plan.ToDismantle.Count} 张";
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
                for (var i = 0; i < kv.Value; i++) sb.Append('+');
            }
            else
            {
                for (var i = 0; i < kv.Value; i++) sb.Append(kv.Key);
            }
        }
        return sb.Length == 0 ? "无" : sb.ToString();
    }

    /// <summary>实例身份（与 ForgePlanner 共用）：不受牌堆状态影响的对象标识。</summary>
    internal static string IdentityOf(CardModel card)
    {
        try
        {
            var id = card.Id?.Entry ?? "?";
            return id + "@" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(card).ToString("X");
        }
        catch
        {
            return "?";
        }
    }
}
