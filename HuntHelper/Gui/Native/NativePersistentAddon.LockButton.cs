using System;
using System.Numerics;
using KamiToolKit.Classes;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;

namespace HuntHelper.Gui.Native;

internal abstract partial class NativePersistentAddon
{
    private TextButtonNode? closeLockButton;
    private TextureButtonNode? titleCloseButton;
    private ColorImageNode[]? lockIcon;
    private bool hasConfigButton;
    private Action? configButtonAction;
    private string configButtonTooltip = "";
    private TextButtonNode? titleSmallButton;
    private Action? titleSmallAction;
    private TextButtonNode? titleSmallButton2;
    private Action? titleSmallAction2;

    protected void SetWindowSubtitle(string subtitle)
    {
        if (WindowNode is WindowNode window && window.Subtitle != subtitle)
            window.Subtitle = subtitle;
    }

    protected void AddTitleConfigButton(string tooltip, Action onClick)
    {
        hasConfigButton = true;
        configButtonTooltip = tooltip;
        configButtonAction = onClick;
        if (WindowNode is WindowNode window)
        {
            window.ShowConfigButton = true;
            window.ConfigurationButtonNode.OnClick = () => configButtonAction?.Invoke();
            window.ConfigurationButtonNode.TextTooltip = tooltip;
        }
        ArrangeCloseLock();
    }

    protected void SetTitleConfigVisible(bool visible, string? tooltip = null)
    {
        if (!hasConfigButton) return;
        if (tooltip != null) configButtonTooltip = tooltip;
        if (WindowNode is WindowNode window)
        {
            window.ShowConfigButton = visible;
            window.ConfigurationButtonNode.IsVisible = visible;
            window.ConfigurationButtonNode.TextTooltip = configButtonTooltip;
        }
        ArrangeCloseLock();
    }

    protected void AddTitleSmallButton(string label, string tooltip, Action onClick)
    {
        titleSmallAction = onClick;
        if (WindowNode is not WindowNode window) return;
        titleSmallButton ??= NativeUiStyle.Button(window.HeaderContainerNode, label, () => titleSmallAction?.Invoke(),
            ButtonTextureType.ButtonA, fontSize: 11, height: 21);
        titleSmallButton.String = label;
        titleSmallButton.TextTooltip = tooltip;
        ArrangeCloseLock();
    }

    protected void AddTitleSmallButton2(string label, string tooltip, Action onClick)
    {
        titleSmallAction2 = onClick;
        if (WindowNode is not WindowNode window) return;
        titleSmallButton2 ??= NativeUiStyle.Button(window.HeaderContainerNode, label, () => titleSmallAction2?.Invoke(),
            ButtonTextureType.ButtonA, fontSize: 11, height: 21);
        titleSmallButton2.String = label;
        titleSmallButton2.TextTooltip = tooltip;
        ArrangeCloseLock();
    }

    protected void SetTitleSmallButtonVisible(bool visible)
    {
        if (titleSmallButton != null) titleSmallButton.IsVisible = visible;
    }

    protected void AddCloseLockButton()
    {
        if (WindowNode is not WindowNode window) return;
        // The standard window component handles its own close node and can call
        // the game's Hide directly. Use a separate node that honors Close().
        window.ShowCloseButton = false;
        window.CloseButtonNode.IsEnabled = false;
        window.CloseButtonNode.CollisionNode.IsVisible = false;
        titleCloseButton = new TextureButtonNode
        {
            Size = window.CloseButtonNode.Size,
            TexturePath = "ui/uld/WindowA_Button.tex",
            TextureCoordinates = Vector2.Zero,
            TextureSize = new(28, 28),
            OnClick = CloseByUser,
            TextTooltip = "关闭窗口"
        };
        titleCloseButton.AttachNode(window.HeaderContainerNode);
        closeLockButton = new TextButtonNode
        {
            Size = new(24, 21),
            TextureType = ButtonTextureType.ButtonA,
            OnClick = () =>
            {
                ToggleCloseLock();
                ArrangeCloseLock();
            }
        };
        closeLockButton.AttachNode(window.HeaderContainerNode);
        lockIcon = new ColorImageNode[4];
        for (int i = 0; i < lockIcon.Length; i++)
        {
            lockIcon[i] = new ColorImageNode();
            lockIcon[i].AttachNode(closeLockButton);
        }
        ArrangeCloseLock();
    }

    partial void ArrangeCloseLock()
    {
        if (closeLockButton == null || titleCloseButton == null || lockIcon == null || WindowNode is not WindowNode window) return;
        var closeX = window.CloseButtonNode.X;
        var closeY = window.CloseButtonNode.Y;
        titleCloseButton.Position = window.CloseButtonNode.Position;
        titleCloseButton.IsEnabled = !CloseLocked;
        titleCloseButton.IsVisible = !CloseLocked;

        var lockX = closeX - 28;
        closeLockButton.Position = new(lockX, closeY + 3);
        closeLockButton.TextTooltip = CloseLocked ? "已锁定关闭，单击解锁" : "锁定窗口，防止误关";
        closeLockButton.TextureType = CloseLocked ? ButtonTextureType.ButtonB : ButtonTextureType.ButtonA;
        var color = CloseLocked ? NativeUiStyle.PrimaryButtonText() : ColorHelper.GetColor(50);
        Paint(lockIcon[0], new(7, 10), new(10, 7), color);
        Paint(lockIcon[1], new(9, 5), new(6, 1), color);
        Paint(lockIcon[2], new(9, 5), new(1, CloseLocked ? 5 : 3), color);
        Paint(lockIcon[3], new(14, 5), new(1, 5), color);

        var nextRight = lockX - 4;
        if (hasConfigButton && window.ShowConfigButton)
        {
            var cfgWidth = window.ConfigurationButtonNode.Width > 0 ? window.ConfigurationButtonNode.Width : 24f;
            window.ConfigurationButtonNode.Position = new(nextRight - cfgWidth, closeY);
            window.ConfigurationButtonNode.TextTooltip = configButtonTooltip;
            nextRight = window.ConfigurationButtonNode.X - 4;
        }
        if (titleSmallButton is { IsVisible: true })
        {
            titleSmallButton.Size = new(46, 21);
            titleSmallButton.Position = new(nextRight - 46, closeY + 3);
            NativeUiStyle.StyleButton(titleSmallButton, enabled: true);
            nextRight = titleSmallButton.X - 4;
        }
        if (titleSmallButton2 is { IsVisible: true })
        {
            titleSmallButton2.Size = new(46, 21);
            titleSmallButton2.Position = new(nextRight - 46, closeY + 3);
            NativeUiStyle.StyleButton(titleSmallButton2, enabled: true);
        }
    }

    private static void Paint(ColorImageNode node, Vector2 position, Vector2 size, Vector4 color)
    {
        node.Position = position;
        node.Size = size;
        node.Color = color;
    }

    partial void ClearCloseLockButton()
    {
        closeLockButton = null;
        titleCloseButton = null;
        lockIcon = null;
        titleSmallButton = null;
        titleSmallButton2 = null;
        hasConfigButton = false;
        configButtonAction = null;
        titleSmallAction = null;
        titleSmallAction2 = null;
    }
}
