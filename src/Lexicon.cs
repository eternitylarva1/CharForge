using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

namespace CharForge;

public sealed class LexEntry
{
    public CardModel Card = null!;
    public string Title = "";
    /// <summary>牌名里的全部汉字（保留标题顺序，用于显示与按序比较）。</summary>
    public string Glyphs = "";
    public Dictionary<char, int> Need = new();
    /// <summary>汉字总数（含重复）。</summary>
    public int Length;
    /// <summary>首字（无汉字时为 '\0'）。</summary>
    public char First;
    /// <summary>用这个字就能拼出的目标数量；排在前面更容易被可用材料覆盖。</summary>
    public int HitCount;
}

public sealed class ForgeCandidate
{
    public LexEntry Entry = null!;
    public string Leftover = "";
    /// <summary>用掉几个「+」字形卡来升级这张目标牌（0 = 未升级）。</summary>
    public int Upgrade;
}

/// <summary>
/// 运行时词库：进入游戏后从 ModelDb.AllCards 现建，自动包含原版卡、其它 mod 的卡、后续更新的卡。
/// 只取牌名里的汉字；空格与标点忽略。
/// 建库时同时建立索引（首字 / 字数 / 单字倒排），查询只走索引，不扫全量牌池。
/// </summary>
public static class Lexicon
{
    private static readonly object Gate = new();
    private static List<LexEntry>? _entries;

    // ---------- 索引 ----------
    private static Dictionary<char, List<LexEntry>> _byFirst = new();
    private static Dictionary<char, List<LexEntry>> _byGlyph = new();
    private static Dictionary<int, List<LexEntry>> _byLength = new();
    private static List<LexEntry> _sortedByGlyphRarity = new();
    private static Dictionary<char, Dictionary<int, List<LexEntry>>> _byGlyphLength = new();

    /// <summary>索引里单字对应的目标数量上限（建库完成后固定）。</summary>
    public static int GlyphEntriesCount => _sortedByGlyphRarity.Count;

    public static IReadOnlyList<LexEntry> Entries
    {
        get
        {
            lock (Gate) return _entries ??= Build();
        }
    }

    public static void Rebuild()
    {
        lock (Gate) _entries = Build();
    }

    public static bool IsCjk(char c) => (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF);

    /// <summary>牌名/字形里的加号数量（半角 + 与全角 ＋ 都算）。</summary>
    public static int CountPlus(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var n = 0;
        foreach (var ch in text) if (ch == '+' || ch == '＋') n++;
        return n;
    }

    /// <summary>显示用：给目标牌名补上升级加号。</summary>
    public static string DisplayTitle(string baseTitle, int upgrade)
        => upgrade > 0 ? baseTitle + new string('+', upgrade) : baseTitle;

    public static List<char> GlyphsOf(string? text)
    {
        var list = new List<char>();
        if (string.IsNullOrEmpty(text)) return list;
        foreach (var ch in text) if (IsCjk(ch)) list.Add(ch);
        return list;
    }

    private static Dictionary<char, int> Count(IEnumerable<char> chars)
    {
        var d = new Dictionary<char, int>();
        foreach (var ch in chars)
        {
            d.TryGetValue(ch, out var n);
            d[ch] = n + 1;
        }
        return d;
    }

    private static List<LexEntry> Build()
    {
        var list = new List<LexEntry>();
        try
        {
            foreach (var card in ModelDb.AllCards)
            {
                if (card == null) continue;
                if (card is ScratchCard) continue;
                string title;
                try { title = card.Title ?? ""; } catch { continue; }
                var glyphs = GlyphsOf(title);
                if (glyphs.Count == 0) continue;
                list.Add(new LexEntry
                {
                    Card = card,
                    Title = title,
                    Glyphs = new string(glyphs.ToArray()),
                    Need = Count(glyphs),
                    Length = glyphs.Count,
                    First = glyphs[0],
                });
            }
        }
        catch (Exception e)
        {
            Log.Error("构建词库失败：" + e);
        }

        // 稀有度优先（与原顺序一致），建立全部索引
        list.Sort((a, b) =>
        {
            var ra = RarityRank(a.Card.Rarity);
            var rb = RarityRank(b.Card.Rarity);
            if (ra != rb) return rb.CompareTo(ra);
            var t = string.Compare(a.Title, b.Title, StringComparison.Ordinal);
            if (t != 0) return t;
            return string.Compare(a.Card.Id.Entry, b.Card.Id.Entry, StringComparison.Ordinal);
        });

        var byFirst = new Dictionary<char, List<LexEntry>>();
        var byGlyph = new Dictionary<char, List<LexEntry>>();
        var byLength = new Dictionary<int, List<LexEntry>>();
        var byGlyphLength = new Dictionary<char, Dictionary<int, List<LexEntry>>>();
        foreach (var e in list)
        {
            if (!byFirst.TryGetValue(e.First, out var fl)) byFirst[e.First] = fl = new List<LexEntry>();
            fl.Add(e);
            if (!byLength.TryGetValue(e.Length, out var ll)) byLength[e.Length] = ll = new List<LexEntry>();
            ll.Add(e);
            foreach (var ch in e.Need.Keys)
            {
                if (!byGlyph.TryGetValue(ch, out var gl)) byGlyph[ch] = gl = new List<LexEntry>();
                gl.Add(e);
                if (!byGlyphLength.TryGetValue(ch, out var perLen))
                    byGlyphLength[ch] = perLen = new Dictionary<int, List<LexEntry>>();
                if (!perLen.TryGetValue(e.Length, out var perLenList)) perLenList = new List<LexEntry>();
                perLenList.Add(e);
            }
        }
        foreach (var e in list)
        {
            var hits = 0;
            foreach (var ch in e.Need.Keys) if (byGlyph.ContainsKey(ch)) hits++;
            e.HitCount = hits;
        }

        var sorted = new List<LexEntry>(list);
        sorted.Sort((a, b) =>
        {
            var h = b.HitCount.CompareTo(a.HitCount);
            return h != 0 ? h : CompareDefault(a, b);
        });

        lock (Gate)
        {
            _byFirst = byFirst;
            _byGlyph = byGlyph;
            _byLength = byLength;
            _byGlyphLength = byGlyphLength;
            _sortedByGlyphRarity = sorted;
        }
        Log.Info($"词库构建完成：{list.Count} 张牌，单字 {byGlyph.Count} 个，字数分布 {byLength.Count} 档");
        return list;
    }

    public static int CompareDefault(LexEntry a, LexEntry b)
    {
        var ra = RarityRank(a.Card.Rarity);
        var rb = RarityRank(b.Card.Rarity);
        if (ra != rb) return rb.CompareTo(ra);
        var t = string.Compare(a.Title, b.Title, StringComparison.Ordinal);
        if (t != 0) return t;
        return string.Compare(a.Card.Id.Entry, b.Card.Id.Entry, StringComparison.Ordinal);
    }

    /// <summary>按首字索引取候选（可能为空）。</summary>
    public static List<LexEntry> WithFirst(char c)
        => _byFirst.TryGetValue(c, out var l) ? l : new List<LexEntry>();

    /// <summary>按字数索引取候选（可能为空）。</summary>
    public static List<LexEntry> WithLength(int len)
        => _byLength.TryGetValue(len, out var l) ? l : new List<LexEntry>();

    /// <summary>含某字且字数等于 len 的候选（可能为空）。</summary>
    public static List<LexEntry> WithGlyphAndLength(char c, int len)
    {
        if (_byGlyphLength.TryGetValue(c, out var perLen) && perLen.TryGetValue(len, out var l)) return l;
        return new List<LexEntry>();
    }

    public static List<LexEntry> WithGlyph(char c)
        => _byGlyph.TryGetValue(c, out var l) ? l : new List<LexEntry>();

    /// <summary>全部含字目标，按「能命中的字数多者优先」排好；辅助求解按此顺序尝试。</summary>
    public static List<LexEntry> ByGlyphRarity => _sortedByGlyphRarity;

    /// <summary>给定已选字，返回所有能被拼出的原版牌（含剩余字）。走字数与单字索引。</summary>
    public static List<ForgeCandidate> FindTargets(IReadOnlyList<char> selected)
    {
        var pool = Count(selected);
        var result = new List<ForgeCandidate>();
        if (pool.Count == 0) return result;
        var maxLen = 0;
        foreach (var kv in pool) maxLen += kv.Value;

        // 用最短缺字作为主索引（单字倒排），再过滤
        char key = '\0';
        var keyCount = int.MaxValue;
        foreach (var kv in pool)
        {
            if (kv.Value < keyCount) { keyCount = kv.Value; key = kv.Key; }
        }
        var prim = WithGlyph(key);
        if (prim.Count == 0) return result;

        foreach (var entry in prim)
        {
            if (entry.Length > maxLen) continue;
            if (!Covers(pool, entry.Need)) continue;

            var leftover = new System.Text.StringBuilder();
            foreach (var kv in pool)
            {
                var used = entry.Need.TryGetValue(kv.Key, out var u) ? u : 0;
                for (var i = used; i < kv.Value; i++) leftover.Append(kv.Key);
            }
            result.Add(new ForgeCandidate { Entry = entry, Leftover = leftover.ToString() });
        }
        result.Sort((a, b) => CompareDefault(a.Entry, b.Entry));
        return result;
    }

    public static bool Covers(Dictionary<char, int> have, Dictionary<char, int> need)
    {
        foreach (var kv in need)
            if (!have.TryGetValue(kv.Key, out var h) || h < kv.Value) return false;
        return true;
    }

    public static int RarityRank(CardRarity r)
    {
        switch (r)
        {
            case CardRarity.Ancient: return 6;
            case CardRarity.Rare: return 5;
            case CardRarity.Uncommon: return 4;
            case CardRarity.Common: return 3;
            case CardRarity.Basic: return 2;
            case CardRarity.Event: return 2;
            case CardRarity.Token: return 1;
            case CardRarity.Quest: return 1;
            default: return 0;
        }
    }

    public static string RarityName(CardRarity r)
    {
        switch (r)
        {
            case CardRarity.Basic: return "基础";
            case CardRarity.Common: return "普通";
            case CardRarity.Uncommon: return "罕见";
            case CardRarity.Rare: return "稀有";
            case CardRarity.Ancient: return "古代";
            case CardRarity.Event: return "事件";
            case CardRarity.Token: return "衍生";
            case CardRarity.Status: return "状态";
            case CardRarity.Curse: return "诅咒";
            case CardRarity.Quest: return "任务";
            case CardRarity.None: return "特殊";
            default: return r.ToString();
        }
    }

    public static string PoolName(CardModel card)
    {
        string key;
        try { key = card.Pool?.Title ?? ""; } catch { key = ""; }
        switch (key.ToLowerInvariant())
        {
            case "ironclad": return "铁甲战士";
            case "silent": return "静默猎手";
            case "defect": return "故障机器人";
            case "regent": return "储君";
            case "necrobinder": return "亡灵契约师";
            case "fool": return "愚者";
            case "colorless": return "无色";
            case "token": return "衍生";
            case "event": return "事件";
            case "curse": return "诅咒";
            case "status": return "状态";
            case "quest": return "任务";
            default: return string.IsNullOrEmpty(key) ? "未知" : key;
        }
    }
}
