using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

namespace CharForge;

/// <summary>辅助模式的一条完整拆拼路径：拆哪些牌 / 用哪些字形卡 / 消耗哪些字 / 剩什么 / 产物强化等级。</summary>
public sealed class ForgePlan
{
    /// <summary>目标牌的 canonical 条目（未强化）。</summary>
    public LexEntry Target = null!;
    /// <summary>材料：普通牌（会被拆解）或字形卡（会被直接消耗）。顺序：先字形卡，再普通牌。</summary>
    public List<CardModel> Materials = new();
    /// <summary>普通牌中需要拆解的（Materials 的子集）。</summary>
    public List<CardModel> ToDismantle = new();

    /// <summary>被消耗的字：汉字与「+」。</summary>
    public Dictionary<char, int> ConsumedGlyphs = new();
    /// <summary>拆解的普通牌里、拼完目标后多余的字（含升到上限后多余的「+」）。</summary>
    public Dictionary<char, int> Leftover = new();
    /// <summary>产出的强化等级（也等于消耗的「+」数量）。</summary>
    public int Upgrade;
    /// <summary>本路径计算时目标牌的强化上限。</summary>
    public int MaxUpgrade;

    /// <summary>代价：先比要拆的普通牌数量，再比总材料数，再比升级等级高者。</summary>
    public int DismantleCost;
    public int MaterialCost;
    public int Cost;
    /// <summary>缓存用的材料签名（材料身份 + 拆解内容 + 升级等级）。</summary>
    public string Signature = "";
    /// <summary>同一目标下此方案按代价排序的序号。</summary>
    public int Rank;
    /// <summary>是否为该目标的最佳方案。</summary>
    public bool IsBest;

    public string TargetTitle => Lexicon.DisplayTitle(Target.Title, Upgrade);
}

/// <summary>
/// 辅助模式求解器：给定当前材料（手牌或牌组，含已拆字形卡与锁定集合），
/// 用「已有字形卡 + 可拆普通牌」拼出每个目标牌的最小材料路径。
/// 查找目标走 Lexicon 的索引，材料选取走 DFS，结果按材料签名缓存。
/// </summary>
public static class ForgePlanner
{
    private const int MaxDfsDepth = 10;
    private const int MaxDfsNodes = 30000;
    /// <summary>每个目标保留的方案条数上限（按代价排序后截断）。</summary>
    public const int MaxPlansPerTarget = 6;
    /// <summary>没有搜索过滤时，最多返回多少个目标。</summary>
    public const int MaxTargetsUnfiltered = 80;

    // ---------- 牌池快照 ----------

    /// <summary>一种材料类型：可能有多张同标题同强化的普通牌，或同一字的字形卡。</summary>
    private sealed class Type
    {
        public string Key = "";
        public bool IsScratch;
        public string Title = "";
        public int Upgrade;          // 普通牌强化等级（字形卡为 0）
        public Dictionary<char, int> Glyphs = new(); // 汉字（字形卡只有 1 个）
        public int GlyphCount;       // 汉字总数
        public int Plus;             // 该类型提供的「+」数量
        public List<CardModel> Instances = new();
    }

    /// <summary>一次计算的牌池：可拆普通牌（按类型合并）+ 已有字形卡（按字符合并）。</summary>
    private sealed class PoolSnapshot
    {
        public readonly Dictionary<char, List<CardModel>> GlyphCards = new();  // 字 -> 实例列表（含 '+'）
        public readonly Dictionary<char, int> GlyphAvail = new();
        public readonly List<Type> Types = new();
        public int PlusAvail;
        public string Signature = "";

        public static PoolSnapshot Build(IList<CardModel> cards, ICollection<CardModel> locked, CardModel? exclude)
        {
            var snap = new PoolSnapshot();
            var byKey = new Dictionary<string, Type>(StringComparer.Ordinal);
            var typeList = new List<Type>();
            foreach (var c in cards)
            {
                if (c == null) continue;
                if (ReferenceEquals(c, exclude)) continue;
                if (locked != null && locked.Contains(c)) continue;
                string title;
                try { title = c.Title ?? ""; } catch { continue; }

                if (c is ScratchCard)
                {
                    var glyph = title;
                    if (Lexicon.CountPlus(glyph) > 0)
                    {
                        // 加号字形卡与普通字形卡走同一套统计：GlyphCards/GlyphAvail 都记 '+'
                        if (!snap.GlyphCards.TryGetValue('+', out var plist)) snap.GlyphCards['+'] = plist = new List<CardModel>();
                        plist.Add(c);
                        snap.GlyphAvail['+'] = plist.Count;
                        snap.PlusAvail++;
                        var pkey = "S:+";
                        if (!byKey.TryGetValue(pkey, out var pt))
                        {
                            pt = new Type { Key = pkey, IsScratch = true, Title = "+", Plus = 1, GlyphCount = 0 };
                            byKey[pkey] = pt;
                            typeList.Add(pt);
                        }
                        pt.Instances.Add(c);
                        continue;
                    }
                    var chars = Lexicon.GlyphsOf(glyph);
                    if (chars.Count == 0) continue;
                    var ch = chars[0];
                    if (!snap.GlyphCards.TryGetValue(ch, out var list)) snap.GlyphCards[ch] = list = new List<CardModel>();
                    list.Add(c);
                    snap.GlyphAvail[ch] = list.Count;
                    var key = "S:" + ch;
                    if (!byKey.TryGetValue(key, out var t))
                    {
                        t = new Type { Key = key, IsScratch = true, Title = glyph, GlyphCount = 1 };
                        t.Glyphs[ch] = 1;
                        byKey[key] = t;
                        typeList.Add(t);
                    }
                    t.Instances.Add(c);
                    continue;
                }

                // 普通牌
                var g = Lexicon.GlyphsOf(title);
                if (g.Count == 0) continue;
                int up = 0;
                try { up = c.CurrentUpgradeLevel; } catch { }
                if (up < 0) up = 0;
                var nkey = "C:" + title + "#" + up;
                if (!byKey.TryGetValue(nkey, out var nt))
                {
                    nt = new Type { Key = nkey, IsScratch = false, Title = title, Upgrade = up, GlyphCount = g.Count };
                    foreach (var ch in g) { nt.Glyphs.TryGetValue(ch, out var n); nt.Glyphs[ch] = n + 1; }
                    nt.Plus = up;
                    byKey[nkey] = nt;
                    typeList.Add(nt);
                }
                nt.Instances.Add(c);
            }
            snap.PlusAvail = 0;
            foreach (var t in typeList)
            {
                if (t.IsScratch) { snap.PlusAvail += t.Plus * t.Instances.Count; continue; }
                snap.Types.Add(t);
                snap.PlusAvail += t.Plus * t.Instances.Count;
            }

            // 签名：按实例身份（含牌名/强化/牌堆）+ 锁定状态 + 字形卡的字；同名同强化的多张牌也能区分。
            var sb = new System.Text.StringBuilder();
            var ids = new List<string>();
            foreach (var c in cards)
            {
                if (c == null) continue;
                if (ReferenceEquals(c, exclude)) continue;
                var id = ForgeOps.CardIdentity(c);
                if (locked != null && locked.Contains(c)) id += "|LOCK";
                ids.Add(id);
            }
            ids.Sort(StringComparer.Ordinal);
            sb.Append("M:").Append(string.Join(";", ids));
            var gks = snap.GlyphAvail.Keys.ToList();
            gks.Sort();
            sb.Append("|G:");
            foreach (var ch in gks) sb.Append(ch).Append(snap.GlyphAvail[ch]).Append(';');
            var nts = snap.Types.Select(t => t.Key + "x" + t.Instances.Count).ToList();
            nts.Sort(StringComparer.Ordinal);
            sb.Append("|T:");
            foreach (var s in nts) sb.Append(s).Append(';');
            snap.Signature = sb.ToString();
            return snap;
        }
    }

    private sealed class TargetResult
    {
        public List<ForgePlan> Plans = new();
    }

    // ---------- 缓存 ----------

    private sealed class CacheKey : IEquatable<CacheKey>
    {
        public ulong PlayerNetId;
        public string TargetKey = "";
        public string Sig = "";
        public bool Equals(CacheKey? other)
            => other != null && PlayerNetId == other.PlayerNetId && TargetKey == other.TargetKey && Sig == other.Sig;
        public override bool Equals(object? obj) => Equals(obj as CacheKey);
        public override int GetHashCode() => HashCode.Combine(PlayerNetId, TargetKey, Sig);
    }

    private sealed class CacheEntry
    {
        public CacheKey Key = null!;
        public TargetResult Res = new();
    }

    private static readonly Dictionary<CacheKey, CacheEntry> Cache = new();
    private static readonly Queue<CacheKey> CacheOrder = new();
    private const int CacheCap = 128;

    private static List<ForgePlan>? CacheGet(CacheKey key)
    {
        return Cache.TryGetValue(key, out var e) ? e.Res.Plans : null;
    }

    private static void CachePut(CacheKey key, List<ForgePlan> plans)
    {
        if (Cache.ContainsKey(key)) { Cache[key].Res.Plans = plans; return; }
        Cache[key] = new CacheEntry { Key = key, Res = { Plans = plans } };
        CacheOrder.Enqueue(key);
        while (Cache.Count > CacheCap && CacheOrder.Count > 0)
        {
            var old = CacheOrder.Dequeue();
            if (Cache.Remove(old)) break;
        }
    }

    // ---------- 对外 API ----------

    /// <summary>搜索可行目标。filter 为空表示全部（最多 maxTargets 个）。返回每个目标排好序的路径。</summary>
    public static List<ForgePlan> FindPlans(ulong playerNetId, IList<CardModel> cards, ICollection<CardModel> locked,
        CardModel? exclude, string? filter, int maxTargets)
    {
        var result = new List<ForgePlan>();
        try
        {
            var snap = PoolSnapshot.Build(cards, locked, exclude);
            if (snap.Types.Count == 0 && snap.GlyphCards.Count == 0) return result;
            var targets = PickTargets(snap, filter);
            int shown = 0;
            foreach (var entry in targets)
            {
                var plans = SolveFor(playerNetId, entry, snap);
                if (plans == null || plans.Count == 0) continue;
                result.AddRange(plans);
                shown++;
                if (maxTargets > 0 && shown >= maxTargets) break;
            }
        }
        catch (Exception e)
        {
            Log.Error("辅助求解失败：" + e);
        }
        return result;
    }

    /// <summary>只针对一个目标求多条路径（rank 已排好）。</summary>
    public static List<ForgePlan> PlansFor(ulong playerNetId, LexEntry entry, IList<CardModel> cards,
        ICollection<CardModel> locked, CardModel? exclude)
    {
        try
        {
            var snap = PoolSnapshot.Build(cards, locked, exclude);
            return SolveFor(playerNetId, entry, snap) ?? new List<ForgePlan>();
        }
        catch (Exception e)
        {
            Log.Error("辅助单目标求解失败：" + e);
            return new List<ForgePlan>();
        }
    }

    private static List<LexEntry> PickTargets(PoolSnapshot snap, string? filter)
    {
        var all = new List<LexEntry>();
        int totalChars = snap.Types.SelectMany(t => t.Glyphs.Keys).Distinct().Count();
        // 总字数 = 普通牌汉字 + 已有字形卡（含 '+' 以外的字）
        totalChars = 0;
        foreach (var t in snap.Types) totalChars += t.GlyphCount * t.Instances.Count;
        foreach (var kv in snap.GlyphCards)
        {
            if (kv.Key == '+') continue;
            totalChars += kv.Value.Count;
        }
        if (totalChars == 0) return all;

        // 用「单字倒排」做主索引：任取材料里出现的一个字，取它命中的目标
        var candidates = new HashSet<LexEntry>();
        foreach (var ch in snap.GlyphCards.Keys)
            if (ch != '+')
                foreach (var e in Lexicon.WithGlyph(ch)) if (e.Length <= totalChars) candidates.Add(e);
        foreach (var t in snap.Types)
            foreach (var ch in t.Glyphs.Keys)
                foreach (var e in Lexicon.WithGlyph(ch)) if (e.Length <= totalChars) candidates.Add(e);

        var f = (filter ?? "").Trim();
        if (f.Length > 0)
        {
            // 搜索「牌名包含」：在全部牌池里按子串过滤（单字、多字、中间匹配都能命中），不再限定首字。
            var hit = new HashSet<LexEntry>();
            foreach (var e in Lexicon.Entries)
            {
                if (e.Title.Contains(f, StringComparison.Ordinal) && e.Length <= totalChars)
                    hit.Add(e);
            }
            candidates = hit;
        }

        all.AddRange(candidates);
        // 排序：字数少者优先（更容易拼出），再按稀有度/标题
        all.Sort((a, b) =>
        {
            var l = a.Length.CompareTo(b.Length);
            if (l != 0) return l;
            return Lexicon.CompareDefault(a, b);
        });
        return all;
    }

    // ---------- 单目标 DFS ----------

    private sealed class SolveCtx
    {
        public LexEntry Entry = null!;
        public PoolSnapshot Snap = null!;
        public List<Type> UsedTypes = new();
        public int[] Picked = null!;          // 每类用了多少张
        public List<int> Selected = new();    // 已选普通牌类型下标（每个下标可重复）
        public Dictionary<char, int> Produced = new(); // 已拆普通牌产出的字
        public List<ForgePlan> Found = new();
        public HashSet<string> Seen = new(StringComparer.Ordinal);
        public int MaxUpgrade;
        public int Nodes;

        public int DismantleCount => Selected.Count;

        public int ProducedPlus
        {
            get
            {
                int p = 0;
                foreach (var idx in Selected) p += UsedTypes[idx].Plus;
                return p;
            }
        }

        public int ProducedTotalChars
        {
            get
            {
                int p = 0;
                foreach (var kv in Produced) p += kv.Value;
                return p;
            }
        }
    }

    private static List<ForgePlan>? SolveFor(ulong playerNetId, LexEntry entry, PoolSnapshot snap)
    {
        var cacheKey = new CacheKey { PlayerNetId = playerNetId, TargetKey = entry.Card.Id.Entry, Sig = snap.Signature };
        var cached = CacheGet(cacheKey);
        if (cached != null) return cached;

        var ctx = new SolveCtx();
        ctx.Entry = entry;
        ctx.Snap = snap;
        ctx.MaxUpgrade = Math.Max(0, entry.Card.MaxUpgradeLevel);
        foreach (var t in snap.Types)
            if (t.Glyphs.Keys.Any(k => entry.Need.ContainsKey(k))) ctx.UsedTypes.Add(t);
        ctx.Picked = new int[ctx.UsedTypes.Count];

        // 1) 只用已有字形卡
        TryLeaf(ctx);

        // 2) DFS：拆普通牌（按顺序展开，不枚举排列：同一种类型只按需要重复选）
        Dfs(ctx, 0);

        var plans = ctx.Found;
        plans.Sort(ComparePlans);
        if (plans.Count > MaxPlansPerTarget)
        {
            plans = plans.GetRange(0, MaxPlansPerTarget);
        }
        for (int i = 0; i < plans.Count; i++)
        {
            plans[i].Rank = i;
            plans[i].IsBest = i == 0;
        }
        CachePut(cacheKey, plans);
        return plans;
    }

    private static int ComparePlans(ForgePlan a, ForgePlan b)
    {
        var d = a.DismantleCost.CompareTo(b.DismantleCost);
        if (d != 0) return d;
        var m = a.MaterialCost.CompareTo(b.MaterialCost);
        if (m != 0) return m;
        var u = b.Upgrade.CompareTo(a.Upgrade);
        if (u != 0) return u;
        return string.Compare(a.Signature, b.Signature, StringComparison.Ordinal);
    }

    /// <summary>深度优先：决定「需要从哪些普通牌类型拆出多少张」，每一步给一张普通牌能补足尚未满足的字。</summary>
    private static void Dfs(SolveCtx ctx, int startIdx)
    {
        if (ctx.Nodes++ > MaxDfsNodes) return;
        if (ctx.Selected.Count >= MaxDfsDepth) return;

        // 当前状态先尝试用已有字形卡补全
        TryLeaf(ctx);

        // 剪枝：已选普通牌张数不超过目标字数（普通牌只为供字而选），最少也要至少一个字被目标需要
        int targetChars = ctx.Entry.Need.Values.Sum();
        for (int i = startIdx; i < ctx.UsedTypes.Count; i++)
        {
            var t = ctx.UsedTypes[i];
            if (ctx.Picked[i] >= t.Instances.Count) continue;
            // 该类型至少有一个字仍然缺
            bool useful = false;
            foreach (var kv in t.Glyphs)
                if (ctx.Entry.Need.TryGetValue(kv.Key, out var n) && n > 0 && ProducedOf(ctx, kv.Key) < n) { useful = true; break; }
            if (!useful) continue;
            // 限制：拆牌总数不超过目标字数（再多只会更贵）
            if (ctx.Selected.Count >= targetChars) continue;

            ctx.Picked[i]++;
            ctx.Selected.Add(i);
            var delta = new Dictionary<char, int>();
            foreach (var kv in t.Glyphs)
            {
                ProducedOf(ctx, kv.Key, out var before);
                ctx.Produced[kv.Key] = before + kv.Value;
                delta[kv.Key] = kv.Value;
            }

            Dfs(ctx, i);

            foreach (var kv in delta)
            {
                var now = ctx.Produced[kv.Key] - kv.Value;
                if (now <= 0) ctx.Produced.Remove(kv.Key); else ctx.Produced[kv.Key] = now;
            }
            ctx.Selected.RemoveAt(ctx.Selected.Count - 1);
            ctx.Picked[i]--;
        }
    }

    private static int ProducedOf(SolveCtx ctx, char ch)
    {
        return ctx.Produced.TryGetValue(ch, out var n) ? n : 0;
    }

    private static void ProducedOf(SolveCtx ctx, char ch, out int n)
    {
        n = ctx.Produced.TryGetValue(ch, out var v) ? v : 0;
    }

    /// <summary>给定已选普通牌，用已有字形卡补足剩余的字，凑齐就产出一条方案。</summary>
    private static void TryLeaf(SolveCtx ctx)
    {
        if (ctx.Nodes++ > MaxDfsNodes) return;
        var snap = ctx.Snap;
        var entry = ctx.Entry;

        // 剩余需求 = 目标需求 - 已拆出的字
        var remain = new Dictionary<char, int>();
        foreach (var kv in entry.Need)
        {
            var r = kv.Value - ProducedOf(ctx, kv.Key);
            if (r > 0) remain[kv.Key] = r;
        }

        // 用字形卡补
        var usedGlyphs = new Dictionary<char, int>();
        foreach (var kv in remain)
        {
            if (!snap.GlyphAvail.TryGetValue(kv.Key, out var have) || have < kv.Value) return;
            usedGlyphs[kv.Key] = kv.Value;
        }

        // 拆出来的牌的总字数（可能出现超过目标需求的字 → 余字）
        int dismantledPlus = ctx.ProducedPlus;

        // 升级等级 = min(上限, 拆出来的加号 + 可用加号字形卡)
        int plusCardsAvail = snap.GlyphAvail.TryGetValue('+', out var pc) ? pc : 0;
        int upgrade = Math.Min(ctx.MaxUpgrade, dismantledPlus + plusCardsAvail);

        // 没有加号可用时，不必拆「只为了拿 + 而没有目标所需字」的普通牌（当前生产逻辑不会这样选，保持简单）
        int plusGlyphsUsed = Math.Max(0, upgrade - dismantledPlus);
        if (plusGlyphsUsed > plusCardsAvail) return;

        // 材料：字形卡（汉字 + 「+」）与普通牌
        var materials = new List<CardModel>();
        // 1) 拆解普通牌（按类型出现顺序取实例）
        var toDismantle = new List<CardModel>();
        var usedSoFar = new Dictionary<int, int>();
        foreach (var idx in ctx.Selected)
        {
            usedSoFar.TryGetValue(idx, out var n);
            toDismantle.Add(ctx.UsedTypes[idx].Instances[n]);
            usedSoFar[idx] = n + 1;
        }
        // 2) 字形卡
        var glyphCards = new List<CardModel>();
        foreach (var kv in usedGlyphs)
        {
            var list = snap.GlyphCards[kv.Key];
            for (int i = 0; i < kv.Value; i++) glyphCards.Add(list[i]);
        }
        if (plusGlyphsUsed > 0)
        {
            var plist = snap.GlyphCards['+'];
            for (int i = 0; i < plusGlyphsUsed; i++) glyphCards.Add(plist[i]);
        }
        materials.AddRange(glyphCards);
        materials.AddRange(toDismantle);

        int dismantleCost = toDismantle.Count;
        int materialCost = materials.Count;

        // 签名：材料身份 + 拆解内容 + 升级等级（用对象身份而非 GetHashCode，避免同名/同状碰撞）
        var sig = new System.Text.StringBuilder();
        sig.Append("U").Append(upgrade);
        foreach (var c in toDismantle) sig.Append("D").Append(IdOf(c));
        foreach (var c in glyphCards) sig.Append("G").Append(IdOf(c));
        var signature = sig.ToString();
        if (!ctx.Seen.Add(signature)) return;

        // 消耗的字
        var consumed = new Dictionary<char, int>();
        foreach (var kv in entry.Need) consumed[kv.Key] = kv.Value;
        if (upgrade > 0) consumed['+'] = upgrade;

        // 余字：拆出的字超出目标需求的部分（含多余「+」）
        var leftover = new Dictionary<char, int>();
        foreach (var kv in ctx.Produced)
        {
            var used = entry.Need.TryGetValue(kv.Key, out var u) ? u : 0;
            if (kv.Value > used) leftover[kv.Key] = kv.Value - used;
        }
        int plusLeftover = dismantledPlus - upgrade;
        if (plusLeftover > 0) leftover['+'] = plusLeftover;

        var plan = new ForgePlan
        {
            Target = entry,
            Materials = materials,
            ToDismantle = toDismantle,
            ConsumedGlyphs = consumed,
            Leftover = leftover,
            Upgrade = upgrade,
            MaxUpgrade = ctx.MaxUpgrade,
            DismantleCost = dismantleCost,
            MaterialCost = materialCost,
            Cost = materialCost + dismantleCost * 4,
            Signature = signature,
        };
        ctx.Found.Add(plan);
    }

    private static int UsedOf(SolveCtx ctx, int idx)
    {
        return ctx.Picked[idx];
    }

    private static string IdOf(CardModel c)
    {
        try { return ForgeOps.IdentityOf(c); }
        catch { return c.GetHashCode().ToString("X"); }
    }
}
