using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;

namespace CharForge;

/// <summary>顶栏「炼字」按钮：不在战斗时才允许打开。做法同 PalSpire2 的顶栏入口。</summary>
[HarmonyPatch(typeof(NTopBar), "_Ready")]
internal static class ForgeTopBarEntry
{
    private const string ButtonName = "CharForgeTopBarButton";

    [HarmonyPostfix]
    private static void Postfix(NTopBar __instance)
    {
        try
        {
            if (__instance.GetNodeOrNull<Button>(ButtonName) != null) return;

            var button = BuildButton();
            Control? container =
                __instance.GetNodeOrNull<Control>("RightAlignedStuff")
                ?? __instance.GetNodeOrNull<Control>("LeftAlignedStuff")
                ?? __instance.GetNodeOrNull<Control>("RightContainer")
                ?? __instance.GetNodeOrNull<Control>("LeftContainer");

            if (container != null)
            {
                container.AddChild(button);
            }
            else
            {
                __instance.AddChild(button);
                button.AnchorLeft = 1f;
                button.AnchorRight = 1f;
                button.AnchorTop = 0f;
                button.AnchorBottom = 0f;
                button.OffsetLeft = -232f;
                button.OffsetRight = -136f;
                button.OffsetTop = 10f;
                button.OffsetBottom = 46f;
            }
            Log.Info("顶栏按钮已挂载");
        }
        catch (Exception e)
        {
            Log.Error("顶栏按钮挂载失败：" + e);
        }
    }

    private static Button BuildButton()
    {
        var button = new Button
        {
            Name = ButtonName,
            Text = "炼字",
            CustomMinimumSize = new Vector2(96f, 36f),
            TooltipText = "打开炼字坊（仅战斗外可用）",
            FocusMode = Control.FocusModeEnum.None,
        };
        button.AddThemeFontSizeOverride("font_size", 16);

        var normal = new StyleBoxFlat
        {
            BgColor = new Color(0.13f, 0.16f, 0.20f, 0.95f),
            BorderColor = new Color(0.49f, 0.84f, 0.79f, 0.85f),
        };
        normal.SetBorderWidthAll(1);
        normal.SetCornerRadiusAll(6);

        var hover = new StyleBoxFlat
        {
            BgColor = new Color(0.18f, 0.30f, 0.29f, 0.98f),
            BorderColor = new Color(0.62f, 0.93f, 0.88f, 1f),
        };
        hover.SetBorderWidthAll(1);
        hover.SetCornerRadiusAll(6);

        button.AddThemeStyleboxOverride("normal", normal);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hover);

        button.Pressed += () =>
        {
            try
            {
                if (CombatManager.Instance != null && CombatManager.Instance.IsInProgress)
                {
                    ForgeToast.Show("战斗中不能炼字——打完这一场再打开");
                    return;
                }
                ForgeScreen.Toggle(GetLocalPlayer());
            }
            catch (Exception e)
            {
                Log.Error("顶栏按钮点击异常：" + e);
            }
        };
        return button;
    }

    internal static Player? GetLocalPlayer()
    {
        try
        {
            return LocalContext.GetMe(RunManager.Instance?.DebugOnlyGetState());
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>简单的屏幕上方轻提示。</summary>
internal static class ForgeToast
{
    public static void Show(string text)
    {
        try
        {
            if (Engine.GetMainLoop() is not SceneTree tree) return;
            var layer = new CanvasLayer { Layer = 130 };
            var panel = new PanelContainer();
            var style = new StyleBoxFlat
            {
                BgColor = new Color(0.07f, 0.085f, 0.115f, 0.96f),
                BorderColor = new Color(0.49f, 0.84f, 0.79f, 0.8f),
            };
            style.SetBorderWidthAll(1);
            style.SetCornerRadiusAll(10);
            style.ContentMarginLeft = 18;
            style.ContentMarginRight = 18;
            style.ContentMarginTop = 10;
            style.ContentMarginBottom = 10;
            panel.AddThemeStyleboxOverride("panel", style);

            var label = new Label { Text = text };
            label.AddThemeFontSizeOverride("font_size", 16);
            label.AddThemeColorOverride("font_color", new Color(0.93f, 0.94f, 0.96f));
            panel.AddChild(label);
            layer.AddChild(panel);
            tree.Root.AddChild(layer);

            try
            {
                panel.ResetSize();
                var size = panel.GetCombinedMinimumSize();
                var vs = tree.Root.GetVisibleRect().Size;
                panel.Position = new Vector2((vs.X - size.X) / 2f, vs.Y * 0.16f);
            }
            catch
            {
            }

            var timer = tree.CreateTimer(1.8);
            timer.Timeout += () =>
            {
                try { if (GodotObject.IsInstanceValid(layer)) layer.QueueFree(); } catch { }
            };
        }
        catch
        {
        }
    }
}

/// <summary>控制台命令：charforge。</summary>
public sealed class CharForgeConsoleCmd : AbstractConsoleCmd
{
    public override string CmdName => "charforge";
    public override string Args => "";
    public override string Description => "打开/关闭炼字坊";
    public override bool IsNetworked => false;

    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (CombatManager.Instance != null && CombatManager.Instance.IsInProgress)
            return new CmdResult(false, "战斗中不能炼字");
        ForgeScreen.Toggle(issuingPlayer ?? ForgeTopBarEntry.GetLocalPlayer());
        return new CmdResult(true, "炼字坊已切换");
    }
}
