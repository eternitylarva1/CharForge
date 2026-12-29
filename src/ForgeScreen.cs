using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CharForge;

/// <summary>炼字坊主界面：拆字 / 拼字 / 辅助 三页，全部用 Godot 控件自绘，不用游戏默认皮肤。</summary>
public sealed partial class ForgeScreen : CanvasLayer
{
    private static ForgeScreen? _open;

    private enum Mode { Dismantle, Compose, Assist }

    private Player? _player;
    private Mode _mode = Mode.Dismantle;
    private bool _busy;

    private Label _leftTitle = null!;
    private VBoxContainer _leftList = null!;
    private VBoxContainer _assistLeftBox = null!;
    private VBoxContainer _rightHost = null!;
    private Label _statusLabel = null!;
    private Button _actionButton = null!;
    private Button _tabDismantle = null!;
    private Button _tabCompose = null!;
    private Button _tabAssist = null!;
    private Label _subtitle = null!;

    // 拆字状态
    private CardModel? _dismantlePick;

    // 拼字状态
    private readonly HashSet<CardModel> _selected = new();
    private List<ForgeCandidate> _candidates = new();
    private List<ForgeCandidate> _autoHints = new();
    private ForgeCandidate? _target;

    // 辅助状态
    private readonly HashSet<CardModel> _locked = new();
    private string _searchText = "";
    private LineEdit? _searchEdit;
    private string _assistSignature = "";
    private double _assistTimer;
    private List<ForgePlan> _assistPlans = new();
    private List<ForgePlan> _assistTargets = new();
    private ForgePlan? _assistPick;

    private static readonly Color ColBg = new Color(0.069f, 0.078f, 0.110f, 0.985f);
    private static readonly Color ColBorder = new Color(0.30f, 0.35f, 0.46f, 0.9f);
    private static readonly Color ColAccent = new Color(0.49f, 0.84f, 0.79f, 1f);
    private static readonly Color ColText = new Color(0.93f, 0.94f, 0.96f, 1f);
    private static readonly Color ColCream = new Color(0.96f, 0.95f, 0.90f, 1f);
    private static readonly Color ColMuted = new Color(0.62f, 0.67f, 0.75f, 1f);
    private static readonly Color ColRowBg = new Color(0.115f, 0.128f, 0.175f, 0.96f);
    private static readonly Color ColRowSel = new Color(0.12f, 0.26f, 0.25f, 0.98f);
    private static readonly Color ColHintBg = new Color(0.085f, 0.098f, 0.135f, 0.96f);
    private static readonly Color ColGold = new Color(0.95f, 0.80f, 0.45f, 1f);

    // ---------- 打开 / 关闭 ----------

    public static void Toggle(Player? player)
    {
        if (_open != null && GodotObject.IsInstanceValid(_open))
        {
            _open.CloseScreen();
            return;
        }

        if (Engine.GetMainLoop() is not SceneTree tree)
        {
            Log.Warn("SceneTree 不可用，无法打开界面");
            return;
        }

        try
        {
            var screen = new ForgeScreen();
            if (player != null) screen._player = player;
            tree.Root.AddChild(screen);
            screen.Build();
            _open = screen;
            Log.Info("界面已打开");
        }
        catch (Exception e)
        {
            Log.Error("打开界面失败：" + e);
        }
    }

    public static bool IsOpen => _open != null && GodotObject.IsInstanceValid(_open);

    public void CloseScreen()
    {
        if (_open == this) _open = null;
        try
        {
            QueueFree();
        }
        catch
        {
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey k && k.Pressed && k.Keycode == Key.Escape)
        {
            CloseScreen();
            GetViewport()?.SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (_mode != Mode.Assist || _busy || _player == null) return;
        _assistTimer += delta;
        if (_assistTimer < 0.5) return;
        _assistTimer = 0;
        // 轻量检查：只比对签名，变了才重建
        var sig = BuildAssistSignature();
        if (sig != _assistSignature)
        {
            _assistSignature = sig;
            RefreshAssist();
        }
    }

    // ---------- 构造 ----------

    private void Build()
    {
        Layer = 120;
        Name = "CharForgeScreen";

        if (_player == null)
        {
            try { _player = LocalContext.GetMe(RunManager.Instance?.DebugOnlyGetState()); } catch { }
        }

        var viewport = GetViewport().GetVisibleRect().Size;
        float w = Mathf.Clamp(viewport.X - 80f, 720f, 1280f);
        float h = Mathf.Clamp(viewport.Y - 80f, 520f, 820f);

        var dim = new ColorRect { Color = new Color(0.015f, 0.02f, 0.04f, 0.78f) };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(dim);

        var panel = new PanelContainer();
        panel.AnchorLeft = 0.5f;
        panel.AnchorRight = 0.5f;
        panel.AnchorTop = 0.5f;
        panel.AnchorBottom = 0.5f;
        panel.OffsetLeft = -w / 2f;
        panel.OffsetRight = w / 2f;
        panel.OffsetTop = -h / 2f;
        panel.OffsetBottom = h / 2f;
        var style = new StyleBoxFlat { BgColor = ColBg, BorderColor = ColBorder };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(16);
        style.ContentMarginLeft = 26;
        style.ContentMarginRight = 26;
        style.ContentMarginTop = 20;
        style.ContentMarginBottom = 18;
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 14);
        panel.AddChild(root);

        // 顶栏
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 12);
        root.AddChild(header);

        var titleBox = new VBoxContainer();
        titleBox.AddThemeConstantOverride("separation", 2);
        titleBox.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(titleBox);
        titleBox.AddChild(MakeLabel("炼字坊", 30, ColCream, true));
        _subtitle = MakeLabel("拆字 · 拼字", 13, ColMuted);
        titleBox.AddChild(_subtitle);

        _tabDismantle = MakeTabButton("拆 字");
        _tabDismantle.Pressed += () => SwitchMode(Mode.Dismantle);
        header.AddChild(_tabDismantle);

        _tabCompose = MakeTabButton("拼 字");
        _tabCompose.Pressed += () => SwitchMode(Mode.Compose);
        header.AddChild(_tabCompose);

        _tabAssist = MakeTabButton("辅 助");
        _tabAssist.Pressed += () => SwitchMode(Mode.Assist);
        header.AddChild(_tabAssist);

        var close = new Button
        {
            Text = "✕",
            Flat = true,
            CustomMinimumSize = new Vector2(40f, 36f),
            FocusMode = Control.FocusModeEnum.None,
        };
        close.AddThemeFontSizeOverride("font_size", 20);
        close.AddThemeColorOverride("font_color", ColMuted);
        close.AddThemeColorOverride("font_hover_color", ColCream);
        close.Pressed += CloseScreen;
        header.AddChild(close);

        // 主体
        var body = new HBoxContainer();
        body.AddThemeConstantOverride("separation", 20);
        body.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        root.AddChild(body);

        var left = new VBoxContainer();
        left.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        left.AddThemeConstantOverride("separation", 8);
        body.AddChild(left);

        _leftTitle = MakeLabel("", 15, ColText, true);
        left.AddChild(_leftTitle);

        _assistLeftBox = BuildAssistHeader();
        left.AddChild(_assistLeftBox);

        var leftScroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        left.AddChild(leftScroll);

        _leftList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _leftList.AddThemeConstantOverride("separation", 6);
        leftScroll.AddChild(_leftList);

        _rightHost = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(540f, 0f),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _rightHost.AddThemeConstantOverride("separation", 10);
        body.AddChild(_rightHost);

        // 底栏
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 14);
        root.AddChild(footer);

        _statusLabel = MakeLabel("", 14, ColMuted);
        _statusLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        footer.AddChild(_statusLabel);

        _actionButton = new Button
        {
            CustomMinimumSize = new Vector2(220f, 46f),
            FocusMode = Control.FocusModeEnum.None,
        };
        StyleActionButton(_actionButton);
        _actionButton.Pressed += OnActionPressed;
        footer.AddChild(_actionButton);

        RefreshAll();
    }

    private VBoxContainer BuildAssistHeader()
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 6);
        box.Visible = false;

        var searchRow = new HBoxContainer();
        searchRow.AddThemeConstantOverride("separation", 8);
        _searchEdit = new LineEdit
        {
            PlaceholderText = "搜索目标牌名（汉字）",
            CustomMinimumSize = new Vector2(0f, 34f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.Click,
        };
        _searchEdit.Text = _searchText;
        _searchEdit.TextChanged += t =>
        {
            var next = t ?? "";
            if (next == _searchText) return;
            _searchText = next;
            RefreshAssist();
        };
        searchRow.AddChild(_searchEdit);

        var clearBtn = new Button { Text = "清空", CustomMinimumSize = new Vector2(64f, 34f), FocusMode = Control.FocusModeEnum.None };
        clearBtn.Pressed += () =>
        {
            _searchText = "";
            if (_searchEdit != null) _searchEdit.Text = "";
            RefreshAssist();
        };
        searchRow.AddChild(clearBtn);

        var refreshBtn = new Button { Text = "刷新", CustomMinimumSize = new Vector2(64f, 34f), FocusMode = Control.FocusModeEnum.None };
        refreshBtn.Pressed += () =>
        {
            RefreshAssist();
        };
        searchRow.AddChild(refreshBtn);
        box.AddChild(searchRow);
        return box;
    }

    private void SwitchMode(Mode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        _target = null;
        _candidates.Clear();
        _selected.Clear();
        _dismantlePick = null;
        _assistPick = null;
        _statusLabel.Text = "";
        RefreshAll();
    }

    // ---------- 刷新 ----------

    private void RefreshAll()
    {
        StyleTabs();
        RecomputeAutoHints();
        RebuildLeft();
        RebuildRight();
        UpdateFooter();
        _subtitle.Text = _mode == Mode.Assist ? "辅助炼成 · 自动拆拼" : "拆字 · 拼字";
        if (_assistLeftBox != null) _assistLeftBox.Visible = _mode == Mode.Assist;
    }

    private void RecomputeAutoHints()
    {
        _autoHints = _player == null ? new List<ForgeCandidate>() : ForgeOps.AutoHints(_player);
    }

    private void StyleTabs()
    {
        ApplyTabStyle(_tabDismantle, _mode == Mode.Dismantle);
        ApplyTabStyle(_tabCompose, _mode == Mode.Compose);
        ApplyTabStyle(_tabAssist, _mode == Mode.Assist);
    }

    private string BuildAssistSignature()
    {
        if (_player == null) return "no-player";
        // 材料实例身份（含牌名/强化/所在牌堆）+ 锁定状态（按实例区分）+ 搜索词 + 容器类型。
        var cards = ForgeOps.WorkingCards(_player);
        var pool = ForgeOps.PoolSignature(_player, _locked);
        return (ForgeOps.InCombat ? "C:" : "O:") + _searchText + "||" + pool + "||" + cards.Count;
    }

    private void RefreshAssist()
    {
        if (_player == null) return;
        _assistSignature = BuildAssistSignature();
        var cards = ForgeOps.WorkingCards(_player);
        // 清理已不在当前牌堆的锁定项
        _locked.RemoveWhere(c => !cards.Contains(c));
        try
        {
            var filter = _searchText;
            if (string.IsNullOrWhiteSpace(filter))
            {
                _assistPlans = ForgePlanner.FindPlans(_player.NetId, cards, _locked, null, null, ForgePlanner.MaxTargetsUnfiltered);
            }
            else
            {
                _assistPlans = ForgePlanner.FindPlans(_player.NetId, cards, _locked, null, filter, ForgePlanner.MaxTargetsUnfiltered);
            }
        }
        catch (Exception e)
        {
            Log.Error("辅助计算异常：" + e);
            _assistPlans = new List<ForgePlan>();
        }

        // 目标列表：每个目标取最佳路径；方案列表：全部（已按目标/代价排好）
        // 推荐排序：优先「需要拆解的牌少」的目标（只用字形卡就能拼的最省事），同代价按原顺序。
        _assistTargets = _assistPlans.Where(p => p.IsBest)
            .OrderBy(p => p.DismantleCost)
            .ThenBy(p => p.MaterialCost)
            .ThenBy(p => -p.Upgrade)
            .ToList();
        if (_assistPick != null)
        {
            var prevSig = _assistPick.Signature;
            var prevId = _assistPick.Target.Card.Id;
            _assistPick = _assistPlans.FirstOrDefault(p => p.Signature == prevSig && p.Target.Card.Id.Equals(prevId));
        }
        if (_assistPick == null)
            _assistPick = _assistTargets.FirstOrDefault();

        RebuildLeft();
        RebuildRight();
        UpdateFooter();
    }

    private void RebuildLeft()
    {
        if (_mode == Mode.Assist)
        {
            RebuildLeftAssist();
            return;
        }

        Clear(_leftList);

        if (_player == null)
        {
            _leftTitle.Text = "没有进行中的游戏";
            return;
        }

        var deck = ForgeOps.WorkingCards(_player);

        if (_mode == Mode.Dismantle)
        {
            if (_dismantlePick != null && !deck.Contains(_dismantlePick)) _dismantlePick = null;
            int shown = 0;
            foreach (var card in deck)
            {
                if (card is ScratchCard) continue;
                var glyphs = Lexicon.GlyphsOf(SafeTitle(card));
                if (glyphs.Count == 0) continue;
                shown++;
                var btn = MakeRowButton($"{SafeTitle(card)}\n{RowMeta(card)}", false, 16);
                var captured = card;
                btn.Pressed += () =>
                {
                    _dismantlePick = captured;
                    _statusLabel.Text = "";
                    RebuildLeft();
                    RebuildRight();
                    UpdateFooter();
                };
                _leftList.AddChild(btn);
                if (ReferenceEquals(card, _dismantlePick)) ApplyRowStyle(btn, true);
            }
            _leftTitle.Text = shown == 0
                ? "牌组 · 无可拆"
                : $"{(ForgeOps.InCombat ? "手牌" : "牌组")} · 可拆 {shown}";
        }
        else
        {
            // 清掉已不在当前容器里的选中项
            var glyphCards = deck.Where(c => c is ScratchCard).ToList();
            _selected.RemoveWhere(c => !glyphCards.Contains(c));

            int shown = 0;
            foreach (var card in glyphCards)
            {
                shown++;
                var selected = _selected.Contains(card);
                var btn = MakeRowButton($"{SafeTitle(card)}   字形卡", selected, 22);
                var captured = card;
                btn.Pressed += () =>
                {
                    ToggleGlyph(captured);
                };
                _leftList.AddChild(btn);
            }
            _leftTitle.Text = shown == 0
                ? "字形卡 · 无"
                : $"字形卡 · {_selected.Count}/{shown} · 可拼 {_autoHints.Count}";
        }
    }

    private void RebuildLeftAssist()
    {
        _leftTitle.Text = _player == null ? "没有进行中的游戏" : (ForgeOps.InCombat ? "手牌材料" : "牌组材料");
        Clear(_leftList);
        if (_player == null) return;

        var cards = ForgeOps.WorkingCards(_player);
        _locked.RemoveWhere(c => !cards.Contains(c));

        // 当前选中方案用到的材料：拆解牌高亮为「将拆」，字形卡高亮为「将用」。
        var usedDismantle = _assistPick?.ToDismantle ?? new List<CardModel>();
        var usedGlyph = _assistPick?.Materials.Where(c => c is ScratchCard).ToList() ?? new List<CardModel>();
        var usedAll = _assistPick?.Materials ?? new List<CardModel>();
        var usedOther = new List<CardModel>();

        // 先列「本方案会牺牲/消耗的牌」，再列其余材料，方便一眼比较代价。
        var ordered = new List<CardModel>();
        foreach (var c in usedAll) ordered.Add(c);
        foreach (var c in cards) if (!usedAll.Contains(c)) ordered.Add(c);

        foreach (var card in ordered)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);

            var isScratch = card is ScratchCard;
            string title = isScratch ? $"字形卡「{SafeTitle(card)}」" : SafeTitle(card);
            string meta = isScratch ? "直接消耗" : RowMeta(card);

            string tag = "";
            if (usedDismantle.Contains(card)) tag = "【将拆】";
            else if (usedGlyph.Contains(card)) tag = "【将用】";

            bool active = usedAll.Contains(card);
            var btn = MakeRowButton($"{tag}{title}   ·   {meta}", active, 15);
            btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            var capturedCard = card;
            btn.Pressed += () =>
            {
                var t = SafeTitle(capturedCard);
                if (!isScratch) { _searchText = t; if (_searchEdit != null) _searchEdit.Text = t; }
                RefreshAssist();
            };
            row.AddChild(btn);

            var lockBtn = new Button
            {
                Text = _locked.Contains(card) ? "🔒" : "🔓",
                TooltipText = _locked.Contains(card) ? "已锁定：不会进入路径（点击解锁）" : "点击锁定：不会进入路径",
                CustomMinimumSize = new Vector2(40f, 34f),
                FocusMode = Control.FocusModeEnum.None,
                ToggleMode = false,
            };
            var capturedLock = card;
            lockBtn.Pressed += () =>
            {
                if (!_locked.Remove(capturedLock)) _locked.Add(capturedLock);
                _assistPick = null;
                RefreshAssist();
            };
            row.AddChild(lockBtn);

            _leftList.AddChild(row);
        }

        _leftTitle.Text = $"{(_player != null && ForgeOps.InCombat ? "手牌" : "牌组")} · {cards.Count} 张 · 锁定 {_locked.Count}";
    }

    private void ToggleGlyph(CardModel card)
    {
        if (_busy) return;
        if (!_selected.Remove(card)) _selected.Add(card);
        RecomputeCandidates();
        RebuildLeft();
        RebuildRight();
        UpdateFooter();
    }

    private void RecomputeCandidates()
    {
        var glyphs = new List<char>();
        var plusCount = 0;
        foreach (var c in _selected)
        {
            var t = SafeTitle(c);
            glyphs.AddRange(Lexicon.GlyphsOf(t));
            plusCount += Lexicon.CountPlus(t);
        }
        _candidates = Lexicon.FindTargets(glyphs);
        foreach (var cand in _candidates)
        {
            var max = Math.Max(0, cand.Entry.Card.MaxUpgradeLevel);
            cand.Upgrade = Math.Min(plusCount, max);
        }
        if (_target != null)
            _target = _candidates.FirstOrDefault(c => c.Entry.Card.Id.Equals(_target.Entry.Card.Id));
    }

    private void RebuildRight()
    {
        Clear(_rightHost);
        if (_mode == Mode.Dismantle) RebuildRightDismantle();
        else if (_mode == Mode.Compose) RebuildRightCompose();
        else RebuildRightAssist();
    }

    private void RebuildRightDismantle()
    {
        _rightHost.AddChild(MakeLabel("预览", 15, ColAccent, true));

        if (_dismantlePick == null) return;

        var card = _dismantlePick;
        _rightHost.AddChild(BuildPreview(card));
        var glyphs = Lexicon.GlyphsOf(SafeTitle(card));
        var ups = 0;
        try { ups = card.CurrentUpgradeLevel; } catch { }

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        _rightHost.AddChild(row);
        foreach (var ch in glyphs) row.AddChild(MakeGlyphTile(ch.ToString(), false));
        for (var i = 0; i < ups; i++) row.AddChild(MakeGlyphTile("+", false));
        row.AddChild(MakeLabel("→ " + (ForgeOps.InCombat ? "手牌" : "牌组"), 13, ColMuted));
    }

    private void RebuildRightCompose()
    {
        var selectedGlyphs = new List<string>();
        var plusSelected = 0;
        foreach (var c in _selected)
        {
            var t = SafeTitle(c);
            foreach (var ch in Lexicon.GlyphsOf(t)) selectedGlyphs.Add(ch.ToString());
            var p = Lexicon.CountPlus(t);
            plusSelected += p;
            for (var i = 0; i < p; i++) selectedGlyphs.Add("+");
        }

        var autoMode = _selected.Count == 0;

        if (selectedGlyphs.Count > 0)
        {
            _rightHost.AddChild(MakeLabel("已选", 15, ColAccent, true));
            var tiles = new HBoxContainer();
            tiles.AddThemeConstantOverride("separation", 8);
            foreach (var s in selectedGlyphs) tiles.AddChild(MakeGlyphTile(s, true));
            _rightHost.AddChild(tiles);
        }

        var shown = autoMode ? _autoHints : _candidates;
        _rightHost.AddChild(MakeLabel($"可拼 {shown.Count}", 15, ColAccent, true));

        if (shown.Count == 0)
        {
            _rightHost.AddChild(MakeLabel("无", 14, ColMuted));
        }
        else
        {
            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(0f, 170f),
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            };
            _rightHost.AddChild(scroll);

            var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            list.AddThemeConstantOverride("separation", 5);
            scroll.AddChild(list);

            int max = Mathf.Min(shown.Count, 60);
            for (int i = 0; i < max; i++)
            {
                var cand = shown[i];
                bool active = _target != null && _target.Entry.Card.Id.Equals(cand.Entry.Card.Id);
                string extra;
                if (autoMode)
                {
                    var need = new List<string>();
                    foreach (var ch in Lexicon.GlyphsOf(cand.Entry.Title)) need.Add(ch.ToString());
                    for (var j = 0; j < cand.Upgrade; j++) need.Add("+");
                    extra = "   需 " + string.Join(" ", need);
                }
                else
                {
                    var left = cand.Leftover + new string('+', Math.Max(0, plusSelected - cand.Upgrade));
                    extra = left.Length > 0 ? $"   余字 {left}" : "   无余字";
                }
                var title = Lexicon.DisplayTitle(cand.Entry.Title, cand.Upgrade);
                var btn = MakeRowButton($"{title}   ·   {Lexicon.PoolName(cand.Entry.Card)} · {Lexicon.RarityName(cand.Entry.Card.Rarity)}" + extra, active, 15);
                btn.TooltipText = autoMode ? "点一下自动选字并预览" : "预览";
                var captured = cand;
                btn.Pressed += () => OnSuggestionClicked(captured, autoMode);
                list.AddChild(btn);
            }
            if (shown.Count > max)
                list.AddChild(MakeLabel($"… 还有 {shown.Count - max} 个", 12, ColMuted));
        }

        _rightHost.AddChild(MakeLabel("预览", 15, ColAccent, true));

        if (_target == null) return;

        _rightHost.AddChild(BuildPreview(_target.Entry.Card, _target.Upgrade));
        var leftDisplay = _target.Leftover + new string('+', Math.Max(0, plusSelected - _target.Upgrade));
        _rightHost.AddChild(MakeLabel(
            leftDisplay.Length == 0 ? "无余字" : $"余字 {leftDisplay}",
            14, ColMuted));
    }

    // ---------- 辅助：右侧方案列表 + 详情 ----------

    private void RebuildRightAssist()
    {
        if (_player == null)
        {
            _rightHost.AddChild(MakeLabel("没有进行中的游戏", 14, ColMuted));
            return;
        }

        _rightHost.AddChild(MakeLabel(
            _searchText.Trim().Length == 0
                ? $"可炼成目标 {_assistTargets.Count} 个"
                : $"「{_searchText.Trim()}」匹配到 {_assistTargets.Count} 个目标",
            15, ColAccent, true));

        if (_assistTargets.Count == 0)
        {
            _rightHost.AddChild(MakeLabel("没有可行目标（可能材料不足，或目标被锁定/不可生成）", 14, ColMuted));
            return;
        }

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0f, 240f),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _rightHost.AddChild(scroll);

        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(list);

        foreach (var p in _assistTargets)
        {
            var variants = _assistPlans.Where(x => x.Target.Card.Id.Equals(p.Target.Card.Id)).ToList();
            bool active = _assistPick != null && _assistPick.Target.Card.Id.Equals(p.Target.Card.Id)
                          && _assistPick.Signature == p.Signature;
            string line = $"{p.TargetTitle}   ·   {(active ? "当前" : "推荐")}   ·   拆 {p.DismantleCost} / 耗 {p.MaterialCost}";
            var btn = MakeRowButton(line, active, 15);
            btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            var captured = p;
            btn.Pressed += () =>
            {
                _assistPick = captured;
                RebuildLeft();
                RebuildRight();
                UpdateFooter();
            };
            list.AddChild(btn);

            // 同一目标的其他方案（列出前若干条）
            if (variants.Count > 1)
            {
                foreach (var v in variants)
                {
                    if (v.Signature == p.Signature) continue;
                    bool vActive = _assistPick != null && _assistPick.Signature == v.Signature
                                   && _assistPick.Target.Card.Id.Equals(v.Target.Card.Id);
                    var vb = MakeRowButton($"↳ 方案 {v.Rank + 1}：{v.TargetTitle}   ·   拆 {v.DismantleCost} / 耗 {v.MaterialCost}   ·   余字 {TextOf(v.Leftover)}", vActive, 13);
                    var capturedV = v;
                    vb.Pressed += () =>
                    {
                        _assistPick = capturedV;
                        RebuildLeft();
                        RebuildRight();
                        UpdateFooter();
                    };
                    list.AddChild(vb);
                }
            }
        }

        if (_assistPick == null) return;

        // 选中方案详情
        _rightHost.AddChild(MakeLabel("方案详情", 15, ColAccent, true));
        var plan = _assistPick;

        // 当前方案总结：牺牲牌数量 / 余字 / 强化 / 是否仅用字形卡，便于直接比较。
        var summary = $"本方案：拆 {plan.DismantleCost} 张牌，消耗 {plan.MaterialCost} 张材料，余字 {TextOf(plan.Leftover)}，产物 +{plan.Upgrade}" +
                      (plan.DismantleCost == 0 ? "（只用已有字形卡，不拆牌）" : "");
        var summaryLabel = MakeLabel(summary, 13, ColGold);
        summaryLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        summaryLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _rightHost.AddChild(summaryLabel);

        var detail = new PanelContainer();
        detail.AddThemeStyleboxOverride("panel", Box(ColHintBg, ColBorder, 10, 1, 12, 10));
        _rightHost.AddChild(detail);
        var dv = new VBoxContainer();
        dv.AddThemeConstantOverride("separation", 4);
        detail.AddChild(dv);

        dv.AddChild(MakeLabel($"目标：{plan.TargetTitle}", 18, ColCream, true));

        var sac = plan.ToDismantle.Count == 0
            ? "无（只用已有字形卡）"
            : string.Join("、", plan.ToDismantle.Select(c => SafeTitle(c)));
        AddWrapped(dv, $"需要牺牲的牌：{sac}");
        if (plan.ToDismantle.Count > 0)
            AddWrapped(dv, $"牺牲牌产出：{string.Join(" ", plan.ToDismantle.Select(ProducedText))}");

        AddWrapped(dv, $"消耗的文字：{TextOf(plan.ConsumedGlyphs)}");
        AddWrapped(dv, $"剩余的文字：{TextOf(plan.Leftover)}");
        AddWrapped(dv, $"产物强化：+{plan.Upgrade}（上限 +{plan.MaxUpgrade}）");
        AddWrapped(dv, $"代价：拆 {plan.DismantleCost} 张 · 总材料 {plan.MaterialCost} 张");
        AddWrapped(dv, "其他方案见上方「↳」；锁定的卡不会进入路径。");

        _rightHost.AddChild(BuildPreview(plan.Target.Card, plan.Upgrade));
    }

    private static void AddWrapped(VBoxContainer parent, string text)
    {
        var l = MakeLabel(text, 14, ColText);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        parent.AddChild(l);
    }

    private static string ProducedText(CardModel c)
    {
        var t = SafeTitle(c);
        var g = Lexicon.GlyphsOf(t);
        var p = 0;
        try { p = c.CurrentUpgradeLevel; } catch { }
        var sb = new StringBuilder();
        foreach (var ch in g) sb.Append(ch);
        for (int i = 0; i < p; i++) sb.Append('+');
        return sb.Length == 0 ? $"{t}?" : sb.ToString();
    }

    private static string TextOf(Dictionary<char, int> d)
    {
        if (d.Count == 0) return "无";
        var sb = new StringBuilder();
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

    private void OnSuggestionClicked(ForgeCandidate cand, bool autoMode)
    {
        if (_busy) return;
        if (autoMode)
        {
            if (!AutoSelectFor(cand.Entry, cand.Upgrade))
            {
                _statusLabel.Text = "字卡不足";
                return;
            }
        }
        else
        {
            _target = cand;
        }
        RebuildLeft();
        RebuildRight();
        UpdateFooter();
    }

    /// <summary>按一条自动提示，从当前容器字形卡里勾选它需要的最少字卡（含加号），并选中目标牌预览。</summary>
    private bool AutoSelectFor(LexEntry entry, int upgrade)
    {
        if (_player == null) return false;
        var picks = ForgeOps.FindGlyphCardsFor(_player, entry, upgrade);
        if (picks == null) return false;
        _selected.Clear();
        foreach (var p in picks) _selected.Add(p);
        RecomputeCandidates();
        _target = _candidates.FirstOrDefault(c => c.Entry.Card.Id.Equals(entry.Card.Id))
                  ?? _candidates.FirstOrDefault(c => c.Entry.Title == entry.Title);
        if (_target == null) return false;
        return true;
    }

    private void UpdateFooter()
    {
        if (_actionButton == null) return;

        if (_mode == Mode.Dismantle)
        {
            _actionButton.Text = _dismantlePick != null ? $"拆解「{SafeTitle(_dismantlePick)}」" : "拆解";
            _actionButton.Disabled = _busy || _dismantlePick == null;
            _actionButton.TooltipText = "原牌离开" + (ForgeOps.InCombat ? "手牌" : "牌组") + "，每个汉字变成一张字形卡";
        }
        else if (_mode == Mode.Compose)
        {
            _actionButton.Text = _target != null ? $"合成「{Lexicon.DisplayTitle(_target.Entry.Title, _target.Upgrade)}」" : "合成";
            _actionButton.Disabled = _busy || _target == null || _selected.Count == 0;
            _actionButton.TooltipText = "消耗选中的字形卡，余字变回字形卡";
        }
        else
        {
            _actionButton.Text = _assistPick != null ? $"一键炼成「{_assistPick.TargetTitle}」" : "一键炼成";
            _actionButton.Disabled = _busy || _assistPick == null;
            _actionButton.TooltipText = "一次完成拆解普通牌、消耗所需字、生成目标牌并把余字变回字形卡";
        }
    }

    // ---------- 操作 ----------

    private async void OnActionPressed()
    {
        if (_busy) return;
        if (_player == null) return;

        if (_mode == Mode.Assist)
        {
            var plan = _assistPick;
            if (plan == null) return;
            _busy = true;
            UpdateFooter();
            try
            {
                var (ok, msg) = await ForgeOps.ExecutePlanAsync(_player, plan);
                _statusLabel.Text = msg;
                Log.Info(msg);
                _assistPick = null;
            }
            catch (Exception e)
            {
                Log.Error("一键炼成异常：" + e);
                _statusLabel.Text = "一键炼成失败，看 CharForge.log";
            }
            _busy = false;
            RefreshAssist();
            return;
        }

        if (_mode == Mode.Dismantle)
        {
            var pick = _dismantlePick;
            if (pick == null) return;
            _busy = true;
            UpdateFooter();
            try
            {
                var (ok, msg) = await ForgeOps.DismantleAsync(_player, pick);
                _statusLabel.Text = msg;
                _dismantlePick = null;
                Log.Info(msg);
            }
            catch (Exception e)
            {
                Log.Error("拆解异常：" + e);
                _statusLabel.Text = "拆解失败，看 CharForge.log";
            }
            _busy = false;
            RefreshAll();
            return;
        }

        var target = _target;
        if (target == null) return;
        var selected = _selected.ToList();
        if (selected.Count == 0) return;

        _busy = true;
        UpdateFooter();
        try
        {
            var (ok, msg) = await ForgeOps.ComposeAsync(_player, target, selected);
            _statusLabel.Text = msg;
            _selected.Clear();
            _target = null;
            _candidates.Clear();
            Log.Info(msg);
        }
        catch (Exception e)
        {
            Log.Error("合成异常：" + e);
            _statusLabel.Text = "合成失败，看 CharForge.log";
        }
        _busy = false;
        RefreshAll();
    }

    // ---------- 预览卡 ----------

    private Control BuildPreview(CardModel card, int upgrade = 0)
    {
        var panel = new PanelContainer();
        var rc = RarityColor(card.Rarity);
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.10f, 0.115f, 0.16f, 0.98f),
            BorderColor = new Color(rc.R, rc.G, rc.B, 0.85f),
        };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(12);
        style.ContentMarginLeft = 16;
        style.ContentMarginRight = 16;
        style.ContentMarginTop = 14;
        style.ContentMarginBottom = 14;
        panel.AddThemeStyleboxOverride("panel", style);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 14);
        panel.AddChild(row);

        try
        {
            var tex = card.Portrait;
            if (tex != null)
            {
                var tr = new TextureRect
                {
                    Texture = tex,
                    CustomMinimumSize = new Vector2(96f, 128f),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                };
                row.AddChild(tr);
            }
        }
        catch
        {
        }

        var info = new VBoxContainer();
        info.AddThemeConstantOverride("separation", 6);
        info.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(info);

        var titleRow = new HBoxContainer();
        titleRow.AddThemeConstantOverride("separation", 8);
        info.AddChild(titleRow);

        var title = MakeLabel(upgrade > 0 ? Lexicon.DisplayTitle(SafeTitle(card), upgrade) : SafeTitle(card), 24, ColCream, true);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        titleRow.AddChild(title);

        titleRow.AddChild(MakeLabel(CostText(card), 20, ColAccent, true));

        info.AddChild(MakeLabel($"{Lexicon.PoolName(card)} · {Lexicon.RarityName(card.Rarity)} · {TypeName(card.Type)}", 13, ColMuted));

        var desc = MakeLabel(DescText(card, upgrade), 14, ColText);
        desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        info.AddChild(desc);

        return panel;
    }

    // ---------- 样式工具 ----------

    private static string SafeTitle(CardModel card)
    {
        try { return card.Title ?? "?"; } catch { return "?"; }
    }

    private static string RowMeta(CardModel card)
    {
        return $"{Lexicon.RarityName(card.Rarity)} · {TypeName(card.Type)} · {CostText(card)}";
    }

    private static string CostText(CardModel card)
    {
        try
        {
            var cost = card.EnergyCost;
            return cost.CostsX ? "X 费" : $"{cost.Canonical} 费";
        }
        catch
        {
            return "? 费";
        }
    }

    private static string TypeName(CardType t)
    {
        switch (t)
        {
            case CardType.Attack: return "攻击";
            case CardType.Skill: return "技能";
            case CardType.Power: return "能力";
            case CardType.Status: return "状态";
            case CardType.Curse: return "诅咒";
            case CardType.Quest: return "任务";
            default: return t.ToString();
        }
    }

    private static string DescText(CardModel card, int upgrade = 0)
    {
        string s = "";
        if (upgrade > 0)
        {
            try { s = card.GetDescriptionForUpgradePreview(); } catch { s = ""; }
        }
        if (string.IsNullOrWhiteSpace(s))
        {
            try { s = card.GetDescriptionForPile(PileType.None, null); } catch { }
        }
        if (string.IsNullOrWhiteSpace(s))
        {
            try { s = card.Description.GetFormattedText(); } catch { s = ""; }
        }
        s = Regex.Replace(s, @"\[[^\[\]]*\]", "");
        return string.IsNullOrWhiteSpace(s) ? "—" : s;
    }

    private static Color RarityColor(CardRarity r)
    {
        switch (r)
        {
            case CardRarity.Uncommon: return new Color(0.45f, 0.79f, 0.88f);
            case CardRarity.Rare: return new Color(0.95f, 0.80f, 0.45f);
            case CardRarity.Ancient: return new Color(0.80f, 0.60f, 0.95f);
            case CardRarity.Event: return new Color(0.85f, 0.65f, 0.85f);
            case CardRarity.Common: return new Color(0.62f, 0.66f, 0.74f);
            case CardRarity.Basic: return new Color(0.62f, 0.62f, 0.62f);
            default: return new Color(0.55f, 0.55f, 0.55f);
        }
    }

    private static void Clear(Control c)
    {
        var kids = new List<Node>();
        foreach (var ch in c.GetChildren()) kids.Add(ch);
        foreach (var ch in kids)
        {
            c.RemoveChild(ch);
            ch.QueueFree();
        }
    }

    private static Label MakeLabel(string text, int size, Color color, bool bold = false)
    {
        var label = new Label
        {
            Text = text,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var font = GetFont(bold ? FontType.Bold : FontType.Regular);
        if (font != null) label.AddThemeFontOverride("font", font);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static Font? GetFont(FontType type)
    {
        try
        {
            var lang = LocManager.Instance?.Language;
            if (!string.IsNullOrEmpty(lang) && FontManager.NeedsFontSubstitution(lang))
            {
                var f = FontManager.GetSubstituteFont(lang, type);
                if (f != null) return f;
            }
            return FontManager.GetSubstituteFont("zhs", type);
        }
        catch
        {
            return null;
        }
    }

    private static StyleBoxFlat Box(Color bg, Color border, int radius, int borderW, int mx, int my)
    {
        var s = new StyleBoxFlat { BgColor = bg, BorderColor = border };
        s.SetBorderWidthAll(borderW);
        s.SetCornerRadiusAll(radius);
        s.ContentMarginLeft = mx;
        s.ContentMarginRight = mx;
        s.ContentMarginTop = my;
        s.ContentMarginBottom = my;
        return s;
    }

    private static Button MakeTabButton(string text)
    {
        var b = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(108f, 38f),
            FocusMode = Control.FocusModeEnum.None,
        };
        b.AddThemeFontSizeOverride("font_size", 17);
        return b;
    }

    private static void ApplyTabStyle(Button b, bool active)
    {
        var bg = active ? new Color(0.15f, 0.32f, 0.30f, 0.98f) : new Color(0.12f, 0.13f, 0.18f, 0.95f);
        var border = active ? ColAccent : new Color(0.32f, 0.36f, 0.46f, 0.7f);
        var fg = active ? ColCream : ColMuted;
        b.AddThemeStyleboxOverride("normal", Box(bg, border, 8, 1, 12, 8));
        b.AddThemeStyleboxOverride("hover", Box(bg.Lightened(0.10f), border, 8, 1, 12, 8));
        b.AddThemeStyleboxOverride("pressed", Box(bg, border, 8, 1, 12, 8));
        b.AddThemeColorOverride("font_color", fg);
        b.AddThemeColorOverride("font_hover_color", ColCream);
        b.AddThemeColorOverride("font_pressed_color", ColCream);
    }

    private static void StyleActionButton(Button b)
    {
        var bg = new Color(0.15f, 0.36f, 0.33f, 0.98f);
        var border = ColAccent;
        b.AddThemeStyleboxOverride("normal", Box(bg, border, 10, 1, 16, 10));
        b.AddThemeStyleboxOverride("hover", Box(bg.Lightened(0.12f), ColCream, 10, 1, 16, 10));
        b.AddThemeStyleboxOverride("pressed", Box(bg.Darkened(0.15f), border, 10, 1, 16, 10));
        b.AddThemeStyleboxOverride("disabled", Box(new Color(0.10f, 0.12f, 0.16f, 0.9f), new Color(0.30f, 0.33f, 0.40f, 0.6f), 10, 1, 16, 10));
        b.AddThemeFontSizeOverride("font_size", 18);
        b.AddThemeColorOverride("font_color", ColCream);
        b.AddThemeColorOverride("font_hover_color", ColCream);
        b.AddThemeColorOverride("font_pressed_color", ColCream);
        b.AddThemeColorOverride("font_disabled_color", new Color(0.45f, 0.48f, 0.55f, 1f));
    }

    private static Button MakeRowButton(string text, bool selected, int fontSize)
    {
        var b = new Button
        {
            Text = text,
            Alignment = HorizontalAlignment.Left,
            CustomMinimumSize = new Vector2(0f, 46f),
            ClipText = true,
            FocusMode = Control.FocusModeEnum.None,
        };
        b.AddThemeFontSizeOverride("font_size", fontSize);
        ApplyRowStyle(b, selected);
        return b;
    }

    private static void ApplyRowStyle(Button b, bool selected)
    {
        var bg = selected ? ColRowSel : ColRowBg;
        var border = selected ? ColAccent : new Color(0.25f, 0.28f, 0.36f, 0.8f);
        b.AddThemeStyleboxOverride("normal", Box(bg, border, 8, 1, 12, 6));
        b.AddThemeStyleboxOverride("hover", Box(bg.Lightened(0.10f), border, 8, 1, 12, 6));
        b.AddThemeStyleboxOverride("pressed", Box(bg, border, 8, 1, 12, 6));
        b.AddThemeColorOverride("font_color", selected ? ColCream : ColText);
        b.AddThemeColorOverride("font_hover_color", ColCream);
        b.AddThemeColorOverride("font_pressed_color", ColCream);
    }

    private static Control MakeGlyphTile(string glyph, bool selected)
    {
        var panel = new PanelContainer();
        var bg = selected ? ColRowSel : ColRowBg;
        var border = selected ? ColAccent : new Color(0.30f, 0.34f, 0.44f, 0.85f);
        panel.AddThemeStyleboxOverride("panel", Box(bg, border, 8, 1, 10, 3));
        panel.AddChild(MakeLabel(glyph, 28, selected ? ColCream : ColText, true));
        return panel;
    }
}
