using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace CharForge;

public sealed partial class ForgeScreen
{
    private VBoxContainer _newCardsControls = null!;
    private Button _newCardsToggle = null!;
    private Button _newCardsDeckSource = null!;
    private Button _newCardsMissingFilter = null!;
    private bool _showNewCards;
    private bool _newCardsUseDeck = true;
    private bool _onlyMissingOne;
    private bool _newCardsWereUsingHand;
    private double _newCardsTimer;
    private SortedDictionary<char, int> _newCardsInventory = new();
    private HashSet<ModelId> _newCardsOwned = new();
    private IReadOnlyList<NewCardSuggestion> _newCards = Array.Empty<NewCardSuggestion>();
    private NewCardSuggestion? _newCardPick;

    private bool ViewingNewCards => _mode == Mode.Dismantle && _showNewCards;

    private static Vector2 ClampPanelPosition(Vector2 desired, Vector2 size, Rect2 bounds)
    {
        var max = bounds.Position + (bounds.Size - size).Max(Vector2.Zero);
        return desired.Clamp(bounds.Position, max);
    }

    private void EnableTitleDrag(Control title, Control panel)
    {
        var viewport = GetViewport();
        Vector2? pointerOffset = null;
        void Clamp() => panel.Position = ClampPanelPosition(panel.Position, panel.Size, viewport.GetVisibleRect());
        viewport.SizeChanged += Clamp;
        panel.Resized += Clamp;
        TreeExiting += () => viewport.SizeChanged -= Clamp;

        // 只有标题区域接收拖动；页签和关闭钮是兄弟节点，不经过此回调。
        title.MouseFilter = Control.MouseFilterEnum.Stop;
        title.MouseDefaultCursorShape = Control.CursorShape.Move;
        title.GuiInput += input =>
        {
            if (input is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left)
            {
                pointerOffset = button.Pressed ? panel.GetGlobalMousePosition() - panel.Position : null;
                title.AcceptEvent();
            }
            else if (input is InputEventMouseMotion motion && pointerOffset is { } offset)
            {
                if ((motion.ButtonMask & MouseButtonMask.Left) == 0) pointerOffset = null;
                else panel.Position = ClampPanelPosition(panel.GetGlobalMousePosition() - offset, panel.Size, viewport.GetVisibleRect());
                title.AcceptEvent();
            }
        };
    }

    private void BuildNewCardsControls(VBoxContainer parent)
    {
        _newCardsToggle = MakeRowButton("可拼的新卡", false, 16);
        _newCardsToggle.ToggleMode = true;
        _newCardsToggle.TooltipText = "只用已有字形卡查找永久牌组里没有的牌；仅预览";
        _newCardsToggle.Toggled += enabled =>
        {
            if (_busy) return;
            _showNewCards = enabled;
            _newCardPick = null;
            _statusLabel.Text = "";
            RefreshAll();
        };
        parent.AddChild(_newCardsToggle);

        _newCardsControls = new VBoxContainer();
        _newCardsDeckSource = MakeRowButton("仅当前手牌", false, 15);
        _newCardsDeckSource.ToggleMode = true;
        _newCardsDeckSource.Toggled += enabled =>
        {
            _newCardsUseDeck = !enabled;
            _newCardPick = null;
            RefreshAll();
        };
        _newCardsControls.AddChild(_newCardsDeckSource);

        _newCardsMissingFilter = MakeRowButton("只差一字", false, 15);
        _newCardsMissingFilter.ToggleMode = true;
        _newCardsMissingFilter.TooltipText = "只显示恰好缺一张汉字字形卡的目标";
        _newCardsMissingFilter.Toggled += enabled =>
        {
            _onlyMissingOne = enabled;
            _newCardPick = null;
            RefreshAll();
        };
        _newCardsControls.AddChild(_newCardsMissingFilter);
        parent.AddChild(_newCardsControls);
    }

    private void RefreshNewCards(bool force)
    {
        if (_player == null || !ViewingNewCards) return;
        var inCombat = ForgeOps.InCombat;
        var useHand = inCombat && !_newCardsUseDeck;
        var deck = ForgeOps.DeckCards(_player);
        var owned = deck.Select(card => card.Id).ToHashSet();
        var inventory = NewCardSuggestions.CountGlyphs(useHand ? ForgeOps.HandCards(_player) : deck);
        if (!force && _newCardsWereUsingHand == useHand && _newCardsDeckSource.Visible == inCombat &&
            _newCardsOwned.SetEquals(owned) && _newCardsInventory.SequenceEqual(inventory)) return;

        _newCardsWereUsingHand = useHand;
        _newCardsOwned = owned;
        _newCardsInventory = inventory;
        _newCardsDeckSource.Visible = inCombat;
        ApplyRowStyle(_newCardsDeckSource, useHand);
        ApplyRowStyle(_newCardsMissingFilter, _onlyMissingOne);
        _newCards = NewCardSuggestions.Find(inventory, owned, _onlyMissingOne, useHand);
        if (_newCardPick is { } previous)
            _newCardPick = _newCards.FirstOrDefault(candidate => candidate.Entry.Card.Id.Equals(previous.Entry.Card.Id));
        if (force) return; // RefreshAll 紧接着构建列表和预览。
        RebuildLeft();
        RebuildRight();
    }

    private void RebuildLeftNewCards()
    {
        _leftTitle.Text = _onlyMissingOne ? $"只差一字 · {_newCards.Count} 张" : $"可拼的新卡 · {_newCards.Count} 张";
        foreach (var candidate in _newCards)
        {
            var title = Lexicon.DisplayTitle(candidate.Entry.Title, candidate.Upgrade);
            var hint = candidate.Missing is { } missing ? $"缺「{missing}」" : $"需 {candidate.Required}";
            var button = MakeRowButton($"{title} · {hint}", candidate == _newCardPick, 16);
            button.Pressed += () =>
            {
                _newCardPick = candidate;
                foreach (var node in _leftList.GetChildren())
                    if (node is Button row) ApplyRowStyle(row, row == button);
                RebuildRight();
            };
            _leftList.AddChild(button);
        }
    }

    private void RebuildRightNewCards()
    {
        _rightHost.AddChild(MakeLabel("可拼的新卡 · 只读预览", 21, ColGold, true));
        var source = _newCardsWereUsingHand ? "当前手牌" : "永久牌组";
        AddWrapped(_rightHost, $"仅计算{source}中已有的字形卡；永久牌组已拥有的卡牌不显示。");
        var counts = string.Join("、", _newCardsInventory.Select(pair => $"{pair.Key}×{pair.Value}"));
        AddWrapped(_rightHost, $"字形库存（{_newCardsInventory.Values.Sum()} 张）：{(counts.Length == 0 ? "无" : counts)}");
        if (_newCards.Count == 0)
        {
            AddWrapped(_rightHost, _onlyMissingOne ? "没有恰好差一字的新卡。" : "现有字形拼不出永久牌组中没有的卡牌。");
            return;
        }
        if (_newCardPick is not { } candidate)
        {
            AddWrapped(_rightHost, "从左侧点选一张卡牌，查看预览与所需字形。");
            return;
        }
        _rightHost.AddChild(BuildPreview(candidate.Entry.Card, candidate.Upgrade));
        AddWrapped(_rightHost, $"所需字形：{candidate.Required}");
        if (candidate.Missing is { } missing)
            _rightHost.AddChild(MakeLabel($"缺少字形：「{missing}」×1", 16, ColGold, true));
        AddWrapped(_rightHost, $"拼成后剩余字形：{(candidate.Leftover.Length == 0 ? "无" : candidate.Leftover)}");
    }
}
