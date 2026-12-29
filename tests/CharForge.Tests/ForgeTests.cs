using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Monsters;
using TestTheSpire;
using Xunit;

namespace CharForge.Tests;

public sealed class ForgeTests : CombatTestSuite
{
    protected override void ConfigureBattle(CombatTestBattleBuilder battle)
    {
        battle.Player<Ironclad>().AddEnemy<BigDummy>().WithSeed("charforge-tests");
    }

    [Fact]
    public void T01_ScratchCard_已注册()
    {
        Assert.True(ModelDb.Contains(typeof(ScratchCard)), "ScratchCard 没有被 ModelDb 收录");
        var id = ModelDb.GetId(typeof(ScratchCard)).ToString();
        Assert.Contains("SCRATCH_CARD", id);
    }

    [Fact]
    public void T02_词库从运行时牌池现建()
    {
        Lexicon.Rebuild();
        var entries = Lexicon.Entries;
        Assert.True(entries.Count > 500, $"词库条目太少：{entries.Count}");
        Assert.Contains(entries, e => e.Title == "破击");
        Assert.Contains(entries, e => e.Title == "打击");
        Assert.DoesNotContain(entries, e => e.Card is ScratchCard);
    }

    [Fact]
    public void T03_打击加破灭能拼出破击()
    {
        Lexicon.Rebuild();
        var glyphs = new List<char> { '打', '击', '破', '灭' };
        var cands = Lexicon.FindTargets(glyphs);
        var hit = cands.FirstOrDefault(c => c.Entry.Title == "破击");
        Assert.NotNull(hit);
        var left = new string(hit!.Leftover.OrderBy(c => c).ToArray());
        var expect = new string(new[] { '打', '灭' }.OrderBy(c => c).ToArray());
        Assert.Equal(expect, left);
    }

    [Fact]
    public void T04_字形卡_存档往返保留字()
    {
        var canonical = ModelDb.Card<ScratchCard>();
        var card = (ScratchCard)canonical.ToMutable();
        card.Glyph = "打";
        Assert.Equal("打", card.Title);

        var ser = card.ToSerializable();
        var back = (ScratchCard)CardModel.FromSerializable(ser);
        Assert.Equal("打", back.Glyph);
        Assert.Equal("打", back.Title);
    }

    [Fact]
    public async Task T05_拆解一张牌变两张字形卡并进牌组()
    {
        var player = Player;
        var card = player.Deck.Cards.FirstOrDefault(c => c.Title == "打击");
        Assert.NotNull(card);
        var before = player.Deck.Cards.Count;

        var (ok, msg) = await ForgeOps.DismantleAsync(player, card!);
        Assert.True(ok, msg);

        Assert.False(player.Deck.Cards.Any(c => ReferenceEquals(c, card)), "被拆的牌还在牌组里");
        Assert.Equal(before + 1, player.Deck.Cards.Count);
        var glyphs = player.Deck.Cards.OfType<ScratchCard>().Select(s => s.Glyph).ToList();
        Assert.Contains("打", glyphs);
        Assert.Contains("击", glyphs);
    }

    [Fact]
    public async Task T06_用破击两张字形卡拼出破击()
    {
        var player = Player;
        await ForgeOps.AddScratch(player, '破');
        await ForgeOps.AddScratch(player, '击');

        var picked = player.Deck.Cards.OfType<ScratchCard>()
            .Where(s => s.Glyph == "破" || s.Glyph == "击").ToList();
        Assert.Equal(2, picked.Count);

        var glyphs = picked.SelectMany(c => Lexicon.GlyphsOf(c.Title)).ToList();
        var cand = Lexicon.FindTargets(glyphs).FirstOrDefault(x => x.Entry.Title == "破击");
        Assert.NotNull(cand);

        var before = player.Deck.Cards.Count;
        var (ok, msg) = await ForgeOps.ComposeAsync(player, cand, picked);
        Assert.True(ok, msg);
        Assert.Equal(before - 1, player.Deck.Cards.Count);
        Assert.Contains(player.Deck.Cards, c => c.Title == "破击" && !(c is ScratchCard));
    }

    [Fact]
    public async Task T07_界面能打开并关闭()
    {
        Assert.False(ForgeScreen.IsOpen);
        ForgeScreen.Toggle(Player);
        await Task.Delay(80);
        Assert.True(ForgeScreen.IsOpen, "界面没有打开");
        ForgeScreen.Toggle(Player);
        await Task.Delay(80);
        Assert.False(ForgeScreen.IsOpen, "界面没有关闭");
    }

    [Fact]
    public async Task T08_自动提示_不选字也能列出可拼目标并自动挑字卡()
    {
        var player = Player;
        await ForgeOps.AddScratch(player, '破');
        await ForgeOps.AddScratch(player, '击');

        var hints = ForgeOps.AutoHints(player);
        var hit = hints.FirstOrDefault(h => h.Entry.Title == "破击");
        Assert.NotNull(hit);

        var picks = ForgeOps.FindGlyphCardsFor(player, hit!.Entry);
        Assert.NotNull(picks);
        Assert.Equal(2, picks!.Count);
        Assert.Contains(picks, c => c is ScratchCard s && s.Glyph == "破");
        Assert.Contains(picks, c => c is ScratchCard s && s.Glyph == "击");
    }

    [Fact]
    public async Task T09_升级牌拆解会掉出加号字形卡()
    {
        var player = Player;
        var card = player.Deck.Cards.First(c => c.Title == "打击");
        card.UpgradeInternal();
        card.FinalizeUpgradeInternal();
        Assert.Equal(1, card.CurrentUpgradeLevel);

        var (ok, msg) = await ForgeOps.DismantleAsync(player, card);
        Assert.True(ok, msg);

        var glyphs = player.Deck.Cards.OfType<ScratchCard>().Select(s => s.Glyph).ToList();
        Assert.Contains("打", glyphs);
        Assert.Contains("击", glyphs);
        Assert.Contains("+", glyphs);
    }

    [Fact]
    public async Task T10_带加号字形卡拼出升级牌()
    {
        var player = Player;
        await ForgeOps.AddScratch(player, '破');
        await ForgeOps.AddScratch(player, '击');
        await ForgeOps.AddScratch(player, '+');

        var picked = player.Deck.Cards.OfType<ScratchCard>()
            .Where(s => s.Glyph == "破" || s.Glyph == "击" || s.Glyph == "+").ToList();
        Assert.Equal(3, picked.Count);

        var cjk = picked.SelectMany(c => Lexicon.GlyphsOf(c.Title)).ToList();
        var cand = Lexicon.FindTargets(cjk).First(x => x.Entry.Title == "破击");

        var (ok, msg) = await ForgeOps.ComposeAsync(player, cand, picked);
        Assert.True(ok, msg);
        var made = player.Deck.Cards.FirstOrDefault(c => c.Title == "破击+");
        Assert.NotNull(made);
        Assert.True(made!.IsUpgraded);
        Assert.Equal(1, made.CurrentUpgradeLevel);
        Assert.False(player.Deck.Cards.OfType<ScratchCard>().Any(s => s.Glyph == "+"));
    }

    [Fact]
    public async Task T11_多出的加号变回字形卡()
    {
        var player = Player;
        await ForgeOps.AddScratch(player, '破');
        await ForgeOps.AddScratch(player, '击');
        await ForgeOps.AddScratch(player, '+');
        await ForgeOps.AddScratch(player, '+');

        var picked = player.Deck.Cards.OfType<ScratchCard>()
            .Where(s => s.Glyph == "破" || s.Glyph == "击" || s.Glyph == "+").ToList();
        var cjk = picked.SelectMany(c => Lexicon.GlyphsOf(c.Title)).ToList();
        var cand = Lexicon.FindTargets(cjk).First(x => x.Entry.Title == "破击");

        var (ok, msg) = await ForgeOps.ComposeAsync(player, cand, picked);
        Assert.True(ok, msg);
        Assert.Contains(player.Deck.Cards, c => c.Title == "破击+" && c.CurrentUpgradeLevel == 1);
        Assert.Equal(1, player.Deck.Cards.OfType<ScratchCard>().Count(s => s.Glyph == "+"));
    }
}
