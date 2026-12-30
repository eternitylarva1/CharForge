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
    private LineEdit _dismantleSearch = null!;
    private string _dismantleFilter = "";
    private ScrollContainer? _assistTargetScroll;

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

    private static readonly Color ColBg = new Color("171d20");
    private static readonly Color ColBorder = new Color("806647");
    private static readonly Color ColAccent = new Color("82d9bd");
    private static readonly Color ColText = new Color("eee8d8");
    private static readonly Color ColCream = new Color("fff3ce");
    private static readonly Color ColMuted = new Color("b7b4a7");
    private static readonly Color ColRowBg = new Color("293236");
    private static readonly Color ColRowSel = new Color("194d47");
    private static readonly Color ColHintBg = new Color("101719");
    private static readonly Color ColGold = new Color("f1c475");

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
        if (_busy) return;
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
        if (ViewingNewCards && !_busy && _player != null)
        {
            _newCardsTimer += delta;
            if (_newCardsTimer >= 0.5)
            {
                _newCardsTimer = 0;
                RefreshNewCards(force: false);
            }
            return;
        }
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
        ProcessMode = ProcessModeEnum.Always;
        Layer = 120;
        Name = "CharForgeScreen";

        if (_player == null)
        {
            try { _player = LocalContext.GetMe(RunManager.Instance?.DebugOnlyGetState()); } catch { }
        }

        var viewport = GetViewport().GetVisibleRect().Size;
        float w = Math.Min(viewport.X - 32f, 1320f);
        float h = Math.Min(viewport.Y - 36f, 860f);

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
        style.SetCornerRadiusAll(18);
        style.ShadowSize = 22; style.ShadowColor = new Color(0,0,0,.55f);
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
        titleBox.AddChild(MakeLabel("炼 字 坊", 32, ColGold, true));
        _subtitle = MakeLabel("拆字 · 拼字", 13, ColMuted);
        titleBox.AddChild(_subtitle);
        EnableTitleDrag(titleBox, panel);

        _tabDismantle = MakeTabButton("拆解卡牌");
        _tabDismantle.Pressed += () => SwitchMode(Mode.Dismantle);
        header.AddChild(_tabDismantle);

        _tabCompose = MakeTabButton("拼合字形");
        _tabCompose.Pressed += () => SwitchMode(Mode.Compose);
        header.AddChild(_tabCompose);

        _tabAssist = MakeTabButton("自动方案");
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
        var shelf = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = .85f };
        shelf.AddThemeStyleboxOverride("panel", Box(ColHintBg, ColBorder, 12, 0, 16, 16));
        body.AddChild(shelf);
        shelf.AddChild(left);

        _leftTitle = MakeLabel("", 19, ColGold, true);
        left.AddChild(_leftTitle);

        _dismantleSearch = new LineEdit
        {
            PlaceholderText = "按牌名筛选拆解卡牌",
            ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(0f, 36f),
        };
        _dismantleSearch.TextChanged += text =>
        {
            if (_busy) return;
            _dismantleFilter = text.Trim();
            RebuildLeft();
            RebuildRight();
            UpdateFooter();
        };
        left.AddChild(_dismantleSearch);
        BuildNewCardsControls(left);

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
            CustomMinimumSize = Vector2.Zero,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _rightHost.AddThemeConstantOverride("separation", 10);
        var bench = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.15f };
        bench.AddThemeStyleboxOverride("panel", Box(new Color("21292b"), ColBorder, 12, 0, 18, 16));
        body.AddChild(bench);
        var detailScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        bench.AddChild(detailScroll);
        detailScroll.AddChild(_rightHost);

        // 底栏
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 14);
        root.AddChild(new ColorRect { Color = ColBorder, CustomMinimumSize = new Vector2(0,1), MouseFilter = Control.MouseFilterEnum.Ignore });
        root.AddChild(footer);

        _statusLabel = MakeLabel("", 16, ColGold);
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
            var next = (t ?? "").Trim();
            if (_busy || next == _searchText) return;
            _searchText = next;
            _assistTargetScroll = null;
            RefreshAssist();
        };
        searchRow.AddChild(_searchEdit);

        var clearBtn = new Button { Text = "清空", CustomMinimumSize = new Vector2(64f, 34f), FocusMode = Control.FocusModeEnum.None };
        clearBtn.Pressed += () =>
        {
            if (_busy) return;
            _searchText = "";
            if (_searchEdit != null) _searchEdit.Text = "";
            _assistTargetScroll = null;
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
        if (_busy || _mode == mode) return;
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
        RefreshNewCards(force: true);
        if (_mode != Mode.Assist) _assistTargetScroll = null;
        if (_mode == Mode.Assist && _player != null) RefreshAssist();
        else
        {
            RebuildLeft();
            RebuildRight();
            UpdateFooter();
        }
        _subtitle.Text = _mode switch { Mode.Assist => "选目标，锁住要保留的牌", Mode.Compose => "选取字形，预览能拼成的牌", _ => "选一张牌，确认后拆成单字" };
        _dismantleSearch.Visible = _mode == Mode.Dismantle && _player != null && !ViewingNewCards;
        _newCardsToggle.Visible = _mode == Mode.Dismantle && _player != null;
        _newCardsControls.Visible = ViewingNewCards && _player != null;
        ApplyRowStyle(_newCardsToggle, ViewingNewCards);
        if (ViewingNewCards) _subtitle.Text = "只看已有字形能拼什么，不消耗材料";
        if (_assistLeftBox != null) _assistLeftBox.Visible = _mode == Mode.Assist && _player != null;
    }

    private void RecomputeAutoHints()
    {
        _autoHints = _player == null || _mode != Mode.Compose ? new List<ForgeCandidate>() : ForgeOps.AutoHints(_player);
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
        if (_busy || _player == null) return;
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
            if (_assistPick == null) _statusLabel.Text = "原方案已不可用，请重新选择并核对材料。";
        }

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

        if (ViewingNewCards)
        {
            RebuildLeftNewCards();
            return;
        }

        var deck = ForgeOps.WorkingCards(_player);

        if (_mode == Mode.Dismantle)
        {
            if (_dismantlePick != null && !deck.Contains(_dismantlePick)) _dismantlePick = null;
            if (_dismantlePick != null && !SafeTitle(_dismantlePick).Contains(_dismantleFilter, StringComparison.OrdinalIgnoreCase))
            {
                _dismantlePick = null;
                _statusLabel.Text = "";
            }
            int shown = 0;
            foreach (var card in deck)
            {
                if (card is ScratchCard) continue;
                var title = SafeTitle(card);
                if (!title.Contains(_dismantleFilter, StringComparison.OrdinalIgnoreCase)) continue;
                var glyphs = Lexicon.GlyphsOf(title);
                if (glyphs.Count == 0) continue;
                shown++;
                var btn = MakeRowButton($"{title}    ·    {glyphs.Count} 字\n{RowMeta(card)}", false, 17);
                btn.CustomMinimumSize = new Vector2(0,68);
                try { btn.Icon = card.Portrait; btn.ExpandIcon = true; btn.AddThemeConstantOverride("icon_max_width", 68); } catch { }
                var captured = card;
                btn.Pressed += () =>
                {
                    if (_busy) return;
                    _dismantlePick = captured;
                    _statusLabel.Text = $"将移除「{SafeTitle(captured)}」，拆出的字可继续拼牌。";
                    UpdateFooter();
                    foreach (var node in _leftList.GetChildren()) if (node is Button item) ApplyRowStyle(item, item == btn);
                    RebuildRight();

                };
                _leftList.AddChild(btn);
                if (ReferenceEquals(card, _dismantlePick)) ApplyRowStyle(btn, true);
            }
            _leftTitle.Text = shown == 0
                ? (_dismantleFilter.Length == 0 ? "没有可拆的牌" : "没有匹配的卡牌")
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
            var label = MakeLabel($"{tag}{title} · {meta}", 15, active ? ColAccent : ColText);
            label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.TooltipText = label.Text;
            label.MouseFilter = Control.MouseFilterEnum.Stop;
            row.AddChild(label);

            var locked = _locked.Contains(card);
            var lockBtn = new Button
            {
                Text = locked ? "解锁" : "锁定",
                TooltipText = locked ? "已锁定：不会用于自动方案" : "保留此牌，不用于自动方案",
                CustomMinimumSize = new Vector2(62f, 36f),
            };
            ApplyRowStyle(lockBtn, locked);
            var capturedLock = card;
            lockBtn.Pressed += () =>
            {
                if (_busy) return;
                if (!_locked.Remove(capturedLock)) _locked.Add(capturedLock);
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
        if (ViewingNewCards) RebuildRightNewCards();
        else if (_mode == Mode.Dismantle) RebuildRightDismantle();
        else if (_mode == Mode.Compose) RebuildRightCompose();
        else RebuildRightAssist();
    }

    private void RebuildRightDismantle()
    {
        _rightHost.AddChild(MakeLabel("拆解预览", 21, ColGold, true));

        if (_dismantlePick == null)
        {
            _rightHost.AddChild(MakeLabel("从左侧选一张牌", 25, ColCream, true));
            AddWrapped(_rightHost, "牌名中的每个汉字都会变成一张字形卡。强化等级会拆成额外的加号。确认前不会消耗原牌。");
            return;
        }

        var card = _dismantlePick;
        _rightHost.AddChild(BuildPreview(card));
        var glyphs = Lexicon.GlyphsOf(SafeTitle(card));
        var ups = 0;
        try { ups = card.CurrentUpgradeLevel; } catch { }

        _rightHost.AddChild(MakeLabel($"获得 {glyphs.Count + ups} 张字形卡", 19, ColAccent, true));
        var row = new HFlowContainer();
        row.AddThemeConstantOverride("separation", 8);
        _rightHost.AddChild(row);
        foreach (var ch in glyphs) row.AddChild(MakeGlyphTile(ch.ToString(), true));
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
            var tiles = new HFlowContainer();
            tiles.AddThemeConstantOverride("separation", 8);
            foreach (var s in selectedGlyphs) tiles.AddChild(MakeGlyphTile(s, true));
            _rightHost.AddChild(tiles);
        }

        var shown = autoMode ? _autoHints : _candidates;
        var heading = new HBoxContainer();
        var count = MakeLabel($"可拼 {shown.Count}", 15, ColAccent, true);
        count.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        heading.AddChild(count);
        if (!autoMode)
        {
            var clear = MakeRowButton("清空选字", false, 15);
            clear.ClipText = false;
            clear.Pressed += () =>
            {
                if (_busy) return;
                _selected.Clear();
                _target = null;
                _candidates.Clear();
                _statusLabel.Text = "";
                RefreshAll();
            };
            heading.AddChild(clear);
        }
        _rightHost.AddChild(heading);

        if (shown.Count == 0)
        {
            AddWrapped(_rightHost, autoMode ? "现有字形拼不成牌。可先拆解卡牌，或到自动方案直接寻找目标。" : "选中的字形拼不成牌；试着增减字形，或清空选字查看推荐。");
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

        var previousScroll = _assistTargetScroll?.ScrollVertical ?? 0;
        _assistTargetScroll = null;
        var search = _searchText.Trim();
        var heading = MakeLabel(search.Length == 0
            ? $"可炼成目标 · {_assistTargets.Count} 个"
            : $"搜索结果 · {_assistTargets.Count} 个", 17, ColAccent, true);
        _rightHost.AddChild(heading);

        if (_assistTargets.Count == 0)
        {
            AddWrapped(_rightHost, search.Length == 0
                ? "当前材料没有可用方案。可解锁部分材料，或等有更多卡牌后再试。"
                : "没有符合牌名且当前能炼成的目标。可缩短搜索词，或检查材料锁定状态。");
            return;
        }

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0f, 160f),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _assistTargetScroll = scroll;
        _rightHost.AddChild(scroll);
        scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, previousScroll);

        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(list);

        foreach (var p in _assistTargets)
        {
            bool active = _assistPick != null && _assistPick.Target.Card.Id.Equals(p.Target.Card.Id);
            var btn = MakeRowButton($"{p.TargetTitle} · {Lexicon.PoolName(p.Target.Card)} · 最少拆 {p.DismantleCost} / 耗 {p.MaterialCost}", active, 15);
            btn.Pressed += () => SelectAssistPlan(p);
            list.AddChild(btn);
        }

        if (_assistPick == null)
        {
            AddWrapped(_rightHost, "先选一个目标，再核对要拆的牌和会剩下的字形。选中前不会默认炼成任何牌。");
            return;
        }

        var variants = _assistPlans.Where(p => p.Target.Card.Id.Equals(_assistPick.Target.Card.Id)).ToList();
        if (variants.Count > 1)
        {
            _rightHost.AddChild(MakeLabel("选择材料方案", 15, ColAccent, true));
            foreach (var v in variants)
            {
                var active = v.Signature == _assistPick.Signature;
                var btn = MakeRowButton($"{(active ? "当前" : $"方案 {v.Rank + 1}")} · 拆 {v.DismantleCost} / 耗 {v.MaterialCost} · {v.TargetTitle}", active, 15);
                btn.Pressed += () => SelectAssistPlan(v);
                _rightHost.AddChild(btn);
            }
        }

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
        AddWrapped(dv, "锁定的卡不会进入自动方案。");

        _rightHost.AddChild(BuildPreview(plan.Target.Card, plan.Upgrade));
    }

    private void SelectAssistPlan(ForgePlan plan)
    {
        if (_busy) return;
        _assistPick = plan;
        _statusLabel.Text = $"目标：{plan.TargetTitle} · 将拆 {plan.DismantleCost} 张牌 · 共耗 {plan.MaterialCost} 张材料";
        RebuildLeft();
        RebuildRight();
        UpdateFooter();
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
        _dismantleSearch.Editable = !_busy;
        if (_searchEdit != null) _searchEdit.Editable = !_busy;
        _actionButton.ClipText = true;
        _newCardsToggle.Disabled = _busy;
        _actionButton.Visible = !ViewingNewCards;
        if (ViewingNewCards)
        {
            _actionButton.Disabled = true;
            return;
        }

        if (_mode == Mode.Dismantle)
        {
            _actionButton.Text = _busy ? "正在拆解…" : _dismantlePick != null ? "确认拆解" : "请先选择卡牌";
            _actionButton.Disabled = _busy || _dismantlePick == null;
            _actionButton.TooltipText = "原牌离开" + (ForgeOps.InCombat ? "手牌" : "牌组") + "，每个汉字变成一张字形卡";
        }
        else if (_mode == Mode.Compose)
        {
            _actionButton.Text = _busy ? "正在合成…" : _target != null ? "确认合成" : "请先选择成品";
            _actionButton.Disabled = _busy || _target == null || _selected.Count == 0;
            _actionButton.TooltipText = "消耗选中的字形卡，余字变回字形卡";
        }
        else
        {
            _actionButton.Text = _busy ? "正在炼成…" : _assistPick != null ? "确认炼成" : "请先选择目标";
            _actionButton.Disabled = _busy || _assistPick == null;
            _actionButton.TooltipText = "一次完成拆解普通牌、消耗所需字、生成目标牌并把余字变回字形卡";
        }
    }

    // ---------- 操作 ----------

    private async void OnActionPressed()
    {
        if (_busy || ViewingNewCards) return;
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
                if (ok) _dismantlePick = null;
                Log.Info(msg);
            }
            catch (Exception e)
            {
                Log.Error("拆解异常：" + e);
                _statusLabel.Text = "拆解失败：" + e.Message;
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
            if (ok)
            {
                _selected.Clear();
                _target = null;
                _candidates.Clear();
            }
            else
            {
                var cards = ForgeOps.WorkingCards(_player);
                _selected.RemoveWhere(c => !cards.Contains(c));
                RecomputeCandidates();
            }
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
            BgColor = ColHintBg,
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
        var bg = active ? ColRowSel : ColHintBg;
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
        var bg = new Color("9a442c");
        var border = ColGold;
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
        b.TooltipText = text;
        b.AddThemeFontSizeOverride("font_size", Math.Max(fontSize, 15));
        ApplyRowStyle(b, selected);
        return b;
    }

    private static void ApplyRowStyle(Button b, bool selected)
    {
        var bg = selected ? ColRowSel : ColRowBg;
        var border = selected ? ColAccent : ColRowBg;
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
