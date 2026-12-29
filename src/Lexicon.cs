using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;

namespace CharForge;

public sealed class LexEntry
{
    public CardModel Card = null!;
    public string Title = "";
    public Dictionary<char, int> Need = new();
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
/// </summary>
public static class Lexicon
{
    private static readonly object Gate = new();
    private static List<LexEntry>? _entries;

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
                list.Add(new LexEntry { Card = card, Title = title, Need = Count(glyphs) });
            }
        }
        catch (Exception e)
        {
            Log.Error("构建词库失败：" + e);
        }
        Log.Info($"词库构建完成：{list.Count} 张牌");
        return list;
    }

    /// <summary>给定已选字，返回所有能被拼出的原版牌（含剩余字）。</summary>
    public static List<ForgeCandidate> FindTargets(IReadOnlyList<char> selected)
    {
        var pool = Count(selected);
        var result = new List<ForgeCandidate>();
        foreach (var entry in Entries)
        {
            if (entry.Need.Count > pool.Count) continue;
            var ok = true;
            foreach (var kv in entry.Need)
            {
                if (!pool.TryGetValue(kv.Key, out var have) || have < kv.Value) { ok = false; break; }
            }
            if (!ok) continue;

            var leftover = new System.Text.StringBuilder();
            foreach (var kv in pool)
            {
                var used = entry.Need.TryGetValue(kv.Key, out var u) ? u : 0;
                for (var i = used; i < kv.Value; i++) leftover.Append(kv.Key);
            }
            result.Add(new ForgeCandidate { Entry = entry, Leftover = leftover.ToString() });
        }
        result.Sort((a, b) =>
        {
            var ra = RarityRank(a.Entry.Card.Rarity);
            var rb = RarityRank(b.Entry.Card.Rarity);
            if (ra != rb) return rb.CompareTo(ra);
            var t = string.Compare(a.Entry.Title, b.Entry.Title, StringComparison.Ordinal);
            if (t != 0) return t;
            return string.Compare(a.Entry.Card.Id.Entry, b.Entry.Card.Id.Entry, StringComparison.Ordinal);
        });
        return result;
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
