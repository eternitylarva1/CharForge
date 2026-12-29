using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BaseLib.Abstracts;
using BaseLib.Utils;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace CharForge;

/// <summary>
/// 「字形卡」——所有拆出来的单字共用这一个牌的注册类型。
/// 显示的字（牌名）由每个实例的 Glyph 参数决定，通过 [SavedProperty] 随存档往返。
/// 1 费、无效果；稀有度 Token，不会进入常规奖励池。
/// </summary>
[Pool(typeof(TokenCardPool))]
public sealed class ScratchCard : CustomCardModel
{
    private string _glyph = "";

    public ScratchCard()
        : base(1, CardType.Skill, CardRarity.Token, TargetType.Self, showInCardLibrary: false)
    {
    }

    /// <summary>这张字形卡显示的字（单个汉字）。</summary>
    [SavedProperty]
    public string Glyph
    {
        get => _glyph;
        set
        {
            AssertMutable();
            _glyph = value ?? "";
        }
    }

    public override string Title => string.IsNullOrEmpty(_glyph) ? "残字" : _glyph;

    /// <summary>战斗中炼字生成的目标牌也可以是任意牌池里的牌，这里放开生成限制。</summary>
    public override bool CanBeGeneratedInCombat => true;

    public override List<(string, string)>? Localization => new List<(string, string)>
    {
        ("title", "残字"),
        ("description", "没有效果。"),
    };

    protected override IEnumerable<DynamicVar> CanonicalVars => Array.Empty<DynamicVar>();

    protected override Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
    {
        return Task.CompletedTask;
    }

    protected override void OnUpgrade()
    {
        // 不可强化：保持 1 费、无效果
    }
}
