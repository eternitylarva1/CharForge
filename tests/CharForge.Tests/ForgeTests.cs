using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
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
    public async Task T05_拆解一张手牌变两张字形卡且不改变牌组()
    {
        var player = Player;
        var card = await EnsureStrikeInHand();
        var deckBefore = player.Deck.Cards.ToArray();
        var before = player.PlayerCombatState!.Hand.Cards.Count;

        var deckStrike = deckBefore.First(c => c.Title == "打击");
        var (rejected, _) = await ForgeOps.DismantleAsync(player, deckStrike);
        Assert.False(rejected);

        var (ok, msg) = await ForgeOps.DismantleAsync(player, card);
        Assert.True(ok, msg);

        Assert.DoesNotContain(player.PlayerCombatState!.Hand.Cards, c => ReferenceEquals(c, card));
        Assert.Equal(deckBefore, player.Deck.Cards.ToArray());
        Assert.Equal(before + 1, player.PlayerCombatState!.Hand.Cards.Count);
        var glyphs = player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>().Select(s => s.Glyph).ToList();
        Assert.Contains("打", glyphs);
        Assert.Contains("击", glyphs);
    }

    [Fact]
    public async Task T06_用破击两张字形卡拼出破击()
    {
        var player = Player;
        await ForgeOps.AddScratch(player, '破');
        await ForgeOps.AddScratch(player, '击');

        var picked = player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>()
            .Where(s => s.Glyph == "破" || s.Glyph == "击").ToList();
        Assert.Equal(2, picked.Count);

        var glyphs = picked.SelectMany(c => Lexicon.GlyphsOf(c.Title)).ToList();
        var cand = Lexicon.FindTargets(glyphs).FirstOrDefault(x => x.Entry.Title == "破击");
        Assert.NotNull(cand);

        var before = player.PlayerCombatState!.Hand.Cards.Count;
        var (ok, msg) = await ForgeOps.ComposeAsync(player, cand, picked);
        Assert.True(ok, msg);
        Assert.Equal(before - 1, player.PlayerCombatState!.Hand.Cards.Count);
        Assert.Contains(player.PlayerCombatState!.Hand.Cards, c => c.Title == "破击" && !(c is ScratchCard));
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
        var card = await EnsureStrikeInHand();
        card.UpgradeInternal();
        card.FinalizeUpgradeInternal();
        Assert.Equal(1, card.CurrentUpgradeLevel);

        var (ok, msg) = await ForgeOps.DismantleAsync(player, card);
        Assert.True(ok, msg);

        var glyphs = player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>().Select(s => s.Glyph).ToList();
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

        var picked = player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>()
            .Where(s => s.Glyph == "破" || s.Glyph == "击" || s.Glyph == "+").ToList();
        Assert.Equal(3, picked.Count);

        var cjk = picked.SelectMany(c => Lexicon.GlyphsOf(c.Title)).ToList();
        var cand = Lexicon.FindTargets(cjk).First(x => x.Entry.Title == "破击");

        var (ok, msg) = await ForgeOps.ComposeAsync(player, cand, picked);
        Assert.True(ok, msg);
        var made = player.PlayerCombatState!.Hand.Cards.FirstOrDefault(c => c.Id.Equals(cand.Entry.Card.Id));
        Assert.NotNull(made);
        Assert.True(made!.IsUpgraded);
        Assert.Equal(1, made.CurrentUpgradeLevel);
        Assert.False(player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>().Any(s => s.Glyph == "+"));
    }

    [Fact]
    public async Task T11_多出的加号变回字形卡()
    {
        var player = Player;
        await ForgeOps.AddScratch(player, '破');
        await ForgeOps.AddScratch(player, '击');
        await ForgeOps.AddScratch(player, '+');
        await ForgeOps.AddScratch(player, '+');

        var picked = player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>()
            .Where(s => s.Glyph == "破" || s.Glyph == "击" || s.Glyph == "+").ToList();
        Assert.Equal(4, picked.Count);
        var cjk = picked.SelectMany(c => Lexicon.GlyphsOf(c.Title)).ToList();
        var cand = Lexicon.FindTargets(cjk).First(x => x.Entry.Title == "破击");

        var (ok, msg) = await ForgeOps.ComposeAsync(player, cand, picked);
        Assert.True(ok, msg);
        Assert.Contains(player.PlayerCombatState!.Hand.Cards, c => c.Id.Equals(cand.Entry.Card.Id) && c.CurrentUpgradeLevel == 1);
        Assert.Equal(1, player.PlayerCombatState!.Hand.Cards.OfType<ScratchCard>().Count(s => s.Glyph == "+"));
    }

    [Fact]
    public async Task T12_筛掉已选卡牌会禁用确认拆解()
    {
        await EnsureStrikeInHand();
        Assert.False(ForgeScreen.IsOpen);
        ForgeScreen.Toggle(Player);
        Assert.True(ForgeScreen.IsOpen);
        try
        {
            var screen = Assert.IsType<ForgeScreen>(typeof(ForgeScreen)
                .GetField("_open", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            var list = Field<VBoxContainer>(screen, "_leftList");
            var search = Field<LineEdit>(screen, "_dismantleSearch");
            var confirm = Field<Button>(screen, "_actionButton");
            Assert.True(confirm.Disabled);

            var strike = list.GetChildren().OfType<Button>().First(b => b.Text.StartsWith("打击", StringComparison.Ordinal));
            strike.EmitSignal(Button.SignalName.Pressed);
            Assert.False(confirm.Disabled);

            search.Text = "zz-no-such-card-zz";
            search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
            Assert.Empty(list.GetChildren());
            Assert.True(confirm.Disabled);
        }
        finally
        {
            ForgeScreen.Toggle(Player);
        }
    }

    [Fact]
    public void T13_新卡候选按重字数量判断恰缺一个且按ID排除()
    {
        var entry = Lexicon.Entries.First(e => e.Need.Values.Any(count => count > 1));
        var repeated = entry.Need.First(pair => pair.Value > 1).Key;
        var inventory = new Dictionary<char, int>(entry.Need);
        var extra = new[] { '甲', '乙', '丙', '丁' }.First(glyph => !entry.Need.ContainsKey(glyph));
        inventory[extra] = 2;
        inventory['+'] = entry.Card.MaxUpgradeLevel + 1;
        var owned = new HashSet<ModelId>();
        bool IsTarget(NewCardSuggestion candidate) => candidate.Entry.Card.Id.Equals(entry.Card.Id);

        var exact = Assert.Single(NewCardSuggestions.Find(inventory, owned).Where(IsTarget));
        Assert.Null(exact.Missing);
        Assert.Equal(entry.Glyphs + new string('+', exact.Upgrade), exact.Required);
        Assert.Equal(2, exact.Leftover.Count(glyph => glyph == extra));
        Assert.Equal(1, exact.Leftover.Count(glyph => glyph == '+'));
        Assert.DoesNotContain(NewCardSuggestions.Find(inventory, owned, onlyMissingOne: true), IsTarget);

        inventory[repeated]--;
        Assert.DoesNotContain(NewCardSuggestions.Find(inventory, owned), IsTarget);
        var near = Assert.Single(NewCardSuggestions.Find(inventory, owned, onlyMissingOne: true).Where(IsTarget));
        Assert.Equal(repeated, near.Missing);
        Assert.Equal(exact.Leftover, near.Leftover);
        owned.Add(entry.Card.Id);
        Assert.DoesNotContain(NewCardSuggestions.Find(inventory, owned, onlyMissingOne: true), IsTarget);
        owned.Clear();
        inventory[repeated]--;
        Assert.DoesNotContain(NewCardSuggestions.Find(inventory, owned, onlyMissingOne: true), IsTarget);
        inventory[repeated] += 2;
        owned.Add(entry.Card.Id);
        Assert.DoesNotContain(NewCardSuggestions.Find(inventory, owned), IsTarget);
    }

    [Fact]
    public async Task T14_新卡预览按来源读取字形且不改变手牌或牌组()
    {
        await EnsureStrikeInHand();
        await ForgeOps.AddScratch(Player, '破');
        await ForgeOps.AddScratch(Player, '击');
        var handBefore = ForgeOps.HandCards(Player).ToArray();
        var deckBefore = ForgeOps.DeckCards(Player).ToArray();
        var strikeId = deckBefore.First(c => c.Title == "打击").Id;
        var target = Lexicon.Entries.First(e => e.Title == "破击" && e.Card.CanBeGeneratedInCombat);
        Assert.DoesNotContain(deckBefore, card => card.Id.Equals(target.Card.Id));
        Assert.DoesNotContain(NewCardSuggestions.ForPlayer(Player, useHand: false), s => s.Entry.Card.Id.Equals(target.Card.Id));
        var handHints = NewCardSuggestions.ForPlayer(Player, useHand: true);
        Assert.Contains(handHints, s => s.Entry.Card.Id.Equals(target.Card.Id));
        Assert.DoesNotContain('打', NewCardSuggestions.CountGlyphs(handBefore).Keys);
        await ForgeOps.AddScratch(Player, '打');
        handBefore = ForgeOps.HandCards(Player).ToArray();
        Assert.DoesNotContain(NewCardSuggestions.ForPlayer(Player, useHand: true), s => s.Entry.Card.Id.Equals(strikeId));

        ForgeScreen.Toggle(Player);
        try
        {
            var screen = Assert.IsType<ForgeScreen>(typeof(ForgeScreen)
                .GetField("_open", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            var toggle = Field<Button>(screen, "_newCardsToggle");
            toggle.ButtonPressed = true;
            Assert.False(Field<Button>(screen, "_newCardsMissingFilter").ButtonPressed);
            Assert.False(Field<Button>(screen, "_actionButton").Visible);
            Assert.True(Field<Button>(screen, "_actionButton").Disabled);
            Assert.Empty(Field<VBoxContainer>(screen, "_leftList").GetChildren());
            var handSource = Field<Button>(screen, "_newCardsDeckSource");
            Assert.False(handSource.ButtonPressed);
            handSource.ButtonPressed = true;
            var match = Field<VBoxContainer>(screen, "_leftList").GetChildren().OfType<Button>()
                .First(b => b.Text.StartsWith("破击", StringComparison.Ordinal));
            match.EmitSignal(Button.SignalName.Pressed);
            Assert.Contains(Field<VBoxContainer>(screen, "_rightHost").GetChildren().OfType<Label>(),
                label => label.Text == "所需字形：破击");
            handSource.ButtonPressed = false;
            Assert.Empty(Field<VBoxContainer>(screen, "_leftList").GetChildren());
            Assert.Equal(handBefore, ForgeOps.HandCards(Player).ToArray());
            Assert.Equal(deckBefore, ForgeOps.DeckCards(Player).ToArray());
            toggle.ButtonPressed = false;
            Assert.True(Field<Button>(screen, "_actionButton").Visible);
        }
        finally
        {
            ForgeScreen.Toggle(Player);
        }
    }

    [Fact]
    public void T15_拖动坐标限制在视口内()
    {
        var clamp = typeof(ForgeScreen).GetMethod("ClampPanelPosition", BindingFlags.Static | BindingFlags.NonPublic)!;
        var viewport = new Rect2(0, 0, 1000, 700);
        var size = new Vector2(600, 400);
        Vector2 Clamp(Vector2 desired, Vector2 panelSize) =>
            Assert.IsType<Vector2>(clamp.Invoke(null, new object[] { desired, panelSize, viewport }));
        Assert.Equal(new Vector2(400, 0), Clamp(new Vector2(900, -12), size));
        Assert.Equal(new Vector2(0, 300), Clamp(new Vector2(-12, 900), size));
        Assert.Equal(new Vector2(120, 45), Clamp(new Vector2(120, 45), size));
        Assert.Equal(Vector2.Zero, Clamp(new Vector2(900, 900), new Vector2(1100, 800)));
    }

    private static T Field<T>(ForgeScreen screen, string fieldName) where T : GodotObject =>
        Assert.IsType<T>(typeof(ForgeScreen).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(screen));

    private async Task<CardModel> EnsureStrikeInHand()
    {
        Assert.True(ForgeOps.InCombat);
        var player = Player;
        var hand = player.PlayerCombatState!.Hand;
        var strike = hand.Cards.FirstOrDefault(c => c.Title == "打击");
        if (strike != null) return strike;

        var canonical = Lexicon.Entries.First(e => e.Title == "打击" && e.Card.CanBeGeneratedInCombat).Card;
        var combat = player.Creature.CombatState ?? throw new InvalidOperationException("测试没有进入战斗");
        strike = combat.CreateCard(canonical, player);
        var added = await CardPileCmd.Add(strike, PileType.Hand, skipVisuals: true);
        Assert.True(added.success);
        Assert.Contains(hand.Cards, c => ReferenceEquals(c, strike));
        return strike;
    }
}
