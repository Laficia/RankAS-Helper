using System;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Classes;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;

namespace HuntHelper.Gui.Native;

internal sealed partial class NativeTrainWindow
{
    private NativeScrollViewport? sHeader;
    private TextButtonNode? leaderToggle;
    private LeaderPanel? leaderPanel;

    private sealed class LeaderPanel
    {
        private readonly ResNode root = new();
        private readonly ColorImageNode cardBg = new(), accentStrip = new();
        private readonly ColorImageNode borderTop = new(), borderBottom = new(), borderRight = new();
        private readonly HorizontalLineNode divider;
        private readonly ColorImageNode timerRule = new();
        private readonly TextNode stationHeader, progressText, current, nextLabel, next, timerLabel, countdown, feedback;
        private readonly TextNode currentTrigger, nextTrigger;
        private readonly ProgressBarNode progressBar;
        private readonly TextButtonNode currentLabel, clock, report, sendCoords, copy, sendNext, advance, thanks, undo;
        private TrainLeaderView? shown;
        private readonly NativeLeaderPress press = new();
        private string currentKey = "";

        internal LeaderPanel(NativeTrainWindow owner, NativeScrollViewport header)
        {
            root.AttachNode(header.ContentNode);
            cardBg.AttachNode(root);
            borderTop.AttachNode(root);
            borderBottom.AttachNode(root);
            borderRight.AttachNode(root);
            accentStrip.AttachNode(root);
            divider = NativeUiStyle.Divider(root);
            timerRule.AttachNode(root);

            stationHeader = NativeUiStyle.Label(root, "", 12, ellipsis: false);
            progressText = NativeUiStyle.Label(root, "", 11, AlignmentType.Right, ellipsis: false);
            progressBar = new ProgressBarNode { Size = new(120, 6) };
            progressBar.AttachNode(root);

            current = NativeUiStyle.Label(root, "", 13, ellipsis: false);
            nextLabel = NativeUiStyle.Label(root, "下一站", 12, ellipsis: false);
            next = NativeUiStyle.Label(root, "", 12, ellipsis: false);
            currentTrigger = NativeUiStyle.Label(root, "", 12, ellipsis: false);
            nextTrigger = NativeUiStyle.Label(root, "", 12, ellipsis: false);
            foreach (var field in new[] { current, next, currentTrigger, nextTrigger })
            {
                field.TextFlags = (field.TextFlags & ~TextFlags.Ellipsis) | TextFlags.MultiLine | TextFlags.WordWrap;
                field.AlignmentType = AlignmentType.Left;
            }
            timerLabel = NativeUiStyle.Label(root, "距开怪", 11, AlignmentType.Center, ellipsis: false);
            countdown = NativeUiStyle.Label(root, "", 19, AlignmentType.Center, ellipsis: false);
            feedback = NativeUiStyle.Label(root, "", 11);

            TextButtonNode ActionButton(string text, NativeTrainAction action, string hint, ButtonTextureType type = ButtonTextureType.ButtonB)
            {
                var button = NativeUiStyle.Button(root, text, () =>
                {
                    if (press.Take(action, owner.snapshot?.Leader?.CurrentKey) is { } key)
                        owner.Send(action, key);
                }, type, fontSize: 12, height: 24);
                button.TextTooltip = hint;
                unsafe
                {
                    button.AddEvent(AtkEventType.MouseDown, (_, _, _, _, data) =>
                    {
                        if (data != null && data->MouseData.ButtonId == 0)
                            press.Begin(action, currentKey);
                        else
                        {
                            press.Cancel();
                            if (data != null && data->MouseData.ButtonId == 1 &&
                                action == NativeTrainAction.LeaderAdvance &&
                                owner.snapshot?.Leader is { CanUndo: true } leader)
                            {
                                owner.Send(NativeTrainAction.LeaderUndo, leader.CurrentKey);
                            }
                        }
                    });
                    button.AddLinkedEvent(header.ScrollBarNode, 5, AtkEventType.MouseWheel);
                }
                return button;
            }
            currentLabel = ActionButton("当前站", NativeTrainAction.LeaderCall, TrainLeaderView.CurrentCall, ButtonTextureType.ButtonB);
            currentLabel.LabelNode.FontSize = 11;
            clock = ActionButton("设置开怪时间", NativeTrainAction.LeaderTime, "设置当前站的 ET、LT 或 LT 倒计时时间", ButtonTextureType.ButtonB);
            copy = ActionButton("复制车序", NativeTrainAction.LeaderCopy, "复制剩余车序", ButtonTextureType.ButtonB);
            report = ActionButton("报时", NativeTrainAction.LeaderReport, "播报当前站开怪时间", ButtonTextureType.ButtonB);
            sendCoords = ActionButton("当前坐标", NativeTrainAction.LeaderCoords, "播报当前站坐标宏（预录狭缝自动用芒果点位宏）", ButtonTextureType.ButtonB);
            sendNext = ActionButton("下一站", NativeTrainAction.LeaderNext, "发送下一站 S 车宏，不标记死亡", ButtonTextureType.ButtonB);
            advance = ActionButton("击杀并推进", NativeTrainAction.LeaderAdvance, "标记当前怪物死亡并切换下一站", ButtonTextureType.ButtonA);
            thanks = ActionButton("感谢触发", NativeTrainAction.LeaderThank, "感谢当前站的触发人", ButtonTextureType.ButtonB);
            undo = ActionButton("撤回", NativeTrainAction.LeaderUndo, "撤回上一次带车操作", ButtonTextureType.ButtonB);
        }

        internal bool Visible => root.IsVisible;
        internal void CancelPress() => press.Cancel();
        internal void Hide()
        {
            CancelPress();
            root.IsVisible = false;
        }

        private static float Station(TextNode station, TextNode trigger,
            string text, string contributor, float y, float width, TextButtonNode? thanks = null)
        {
            const float start = NativeLeaderLayout.StationX;
            Place(station, start, y, width, 22);
            station.String = station.TextTooltip = text;
            station.TextColor = NativeUiStyle.TextColor();
            var size = station.GetTextDrawSize(considerScale: false);
            var height = MathF.Max(22, size.Y + 4);
            station.Height = height;
            trigger.IsVisible = contributor.Length != 0;
            if (!trigger.IsVisible) return height;

            var hasButton = thanks != null;
            Place(trigger, start, y, NativeLeaderTriggerLayout.Available(width, hasButton), 22);
            trigger.String = "触发人 " + contributor;
            trigger.TextTooltip = "触发人：" + contributor;
            trigger.TextColor = Accent();
            var person = trigger.GetTextDrawSize(considerScale: false);
            var layout = new NativeLeaderTriggerLayout(width, size.X, height, person.X, person.Y + 4, hasButton);
            if (layout.Inline)
            {
                station.Width = size.X + 4;
                station.Height = layout.LineHeight;
            }
            Place(trigger, start + layout.X, y + layout.Y, layout.TextWidth, layout.LineHeight);
            if (thanks != null)
                Place(thanks, start + layout.ButtonX, y + layout.ButtonY, NativeLeaderTriggerLayout.ButtonWidth, 24);
            return layout.Height;
        }

        private void SetHints(TrainLeaderView view)
        {
            if (shown?.CurrentCallPreview != view.CurrentCallPreview)
                currentLabel.TextTooltip = NativeLeaderHints.CurrentCall(view);
            if (shown?.RoutePreview != view.RoutePreview)
                copy.TextTooltip = NativeLeaderHints.Route(view.RoutePreview);
            if (shown?.ReportPreview != view.ReportPreview)
                report.TextTooltip = view.ReportPreview.Length > 0 ? view.ReportPreview : "暂无可发送的报时信息";
            if (shown?.CurrentCoordsPreview != view.CurrentCoordsPreview)
                sendCoords.TextTooltip = view.CurrentCoordsPreview.Length > 0 ? view.CurrentCoordsPreview : "暂无可发送的当前站坐标";
            if (shown?.NextPreview != view.NextPreview)
                sendNext.TextTooltip = view.NextPreview.Length > 0 ? view.NextPreview : "暂无下一站";
            if (shown?.ThanksPreview != view.ThanksPreview)
                thanks.TextTooltip = view.ThanksPreview.Length > 0 ? view.ThanksPreview : "暂无可发送的感谢信息";
            advance.TextTooltip = view.CanUndo
                ? "左键：标记当前怪物死亡并切换下一站\n右键：撤回上次推进"
                : "标记当前怪物死亡并切换下一站（推进后可右键撤回）";
            shown = view;
        }

        private void PaintCard(float width, float height, bool activeStation)
        {
            Place(cardBg, 0, 0, width, height);
            cardBg.Color = NativeUiStyle.LeaderCardBackdrop();
            var border = NativeUiStyle.LeaderCardBorder();
            Place(borderTop, 0, 0, width, 1);
            borderTop.Color = border;
            Place(borderBottom, 0, MathF.Max(1, height - 1), width, 1);
            borderBottom.Color = border;
            Place(borderRight, MathF.Max(1, width - 1), 0, 1, height);
            borderRight.Color = border;
            Place(accentStrip, 0, 0, 3, height);
            accentStrip.Color = activeStation ? NativeUiStyle.SelectionBar() : border;
        }

        internal float Arrange(TrainLeaderView view, float y, float width)
        {
            if (currentKey != view.CurrentKey || (view.CurrentKey.Length > 0 && shown?.CurrentTrigger != view.CurrentTrigger))
                CancelPress();
            currentKey = view.CurrentKey;
            var hasCurrent = currentKey.Length != 0;
            var showProgress = view.TotalStations > 0;

            // Compact finished/idle bar when no active station exists (no empty box or stray button).
            if (!hasCurrent)
            {
                currentLabel.IsVisible = nextLabel.IsVisible = next.IsVisible = false;
                currentTrigger.IsVisible = nextTrigger.IsVisible = thanks.IsVisible = false;
                timerRule.IsVisible = timerLabel.IsVisible = countdown.IsVisible = false;
                clock.IsVisible = copy.IsVisible = report.IsVisible = sendCoords.IsVisible = sendNext.IsVisible = advance.IsVisible = false;
                divider.IsVisible = false;

                var hasFeedback = view.Feedback.Length > 0;
                var rowH = 30f;
                var totalHeight = rowH + (hasFeedback ? 22f : 0f);
                Place(root, 0, y, width, totalHeight);
                PaintCard(width, totalHeight, activeStation: false);

                var rightReserve = view.CanUndo ? 66f : 10f;
                if (showProgress)
                {
                    current.IsVisible = false;
                    stationHeader.IsVisible = progressBar.IsVisible = progressText.IsVisible = true;
                    Place(stationHeader, 10, 6, 118, 18);
                    stationHeader.String = $"本轮已完成 ({view.CompletedStations}/{view.TotalStations})";
                    stationHeader.TextColor = Accent();

                    var countW = 42f;
                    var countX = width - rightReserve - countW;
                    var barX = 132f;
                    var barW = MathF.Max(36, countX - barX - 8);
                    Place(progressBar, barX, 12, barW, 6);
                    progressBar.BackgroundColor = NativeUiStyle.ProgressTrack();
                    progressBar.BarColor = NativeUiStyle.ProgressFill();
                    progressBar.Progress = Math.Clamp((float)view.CompletedStations / view.TotalStations, 0f, 1f);

                    Place(progressText, countX, 7, countW, 16);
                    progressText.String = $"{view.CompletedStations}/{view.TotalStations}";
                    progressText.TextColor = Muted();
                }
                else
                {
                    stationHeader.IsVisible = progressBar.IsVisible = progressText.IsVisible = false;
                    Place(current, 10, 6, MathF.Max(80, width - rightReserve - 16), 18);
                    current.String = "带车就绪 · 暂无存活 S 怪记录";
                    current.TextColor = Muted();
                }

                undo.IsVisible = view.CanUndo;
                if (view.CanUndo)
                {
                    Place(undo, width - 64, 4, 56, 22);
                    NativeUiStyle.StyleButton(undo, enabled: true);
                }
                feedback.IsVisible = hasFeedback;
                if (hasFeedback)
                {
                    Place(feedback, 10, rowH - 1, width - 20, 18);
                    feedback.String = feedback.TextTooltip = view.Feedback;
                    feedback.TextColor = NativeUiStyle.TextColor();
                }
                shown = view;
                return y + totalHeight + 6;
            }

            var topOffset = showProgress ? 26f : 7f;
            stationHeader.IsVisible = progressText.IsVisible = progressBar.IsVisible = showProgress;
            if (showProgress)
            {
                Place(stationHeader, 10, 5, 112, 18);
                stationHeader.String = $"第 {view.CurrentStation} / {view.TotalStations} 站";
                stationHeader.TextColor = Accent();

                var barX = 126f;
                var barW = MathF.Max(40, width - barX - 58);
                Place(progressBar, barX, 11, barW, 6);
                progressBar.BackgroundColor = NativeUiStyle.ProgressTrack();
                progressBar.BarColor = NativeUiStyle.ProgressFill();
                progressBar.Progress = Math.Clamp((float)view.CompletedStations / view.TotalStations, 0f, 1f);

                Place(progressText, width - 52, 6, 44, 16);
                progressText.String = $"{view.CompletedStations}/{view.TotalStations}";
                progressText.TextColor = Muted();
            }

            var labelWidth = MathF.Max(90, width - 150);
            Place(currentLabel, NativeLeaderLayout.CallX + 6, topOffset, NativeLeaderLayout.CallWidth - 2, 22);
            NativeUiStyle.StyleButton(currentLabel, enabled: view.CanReport, active: view.CanReport);
            nextLabel.TextColor = Muted();
            thanks.IsVisible = view.CurrentTrigger.Length > 0;
            if (thanks.IsVisible)
                NativeUiStyle.StyleButton(thanks, enabled: view.CanThank, active: view.CanThank);

            var stopsHeight = Station(current, currentTrigger,
                view.Current, view.CurrentTrigger, topOffset, labelWidth,
                thanks.IsVisible ? thanks : null);
            nextLabel.IsVisible = next.IsVisible = true;
            Place(nextLabel, 10, topOffset + stopsHeight, 44, 22);
            stopsHeight += Station(next, nextTrigger, view.Next, view.NextTrigger, topOffset + stopsHeight, labelWidth);

            var bounds = new NativeLeaderLayout(width, true, view.CanUndo || view.Feedback.Length > 0, stopsHeight + topOffset - 4);
            var totalHeightActive = bounds.Height + 6;
            Place(root, 0, y, width, totalHeightActive);
            PaintCard(width, totalHeightActive, activeStation: true);

            timerRule.Color = NativeUiStyle.LeaderCardBorder();
            timerRule.IsVisible = timerLabel.IsVisible = countdown.IsVisible = true;
            clock.IsVisible = copy.IsVisible = report.IsVisible = sendCoords.IsVisible = sendNext.IsVisible = advance.IsVisible = true;
            divider.IsVisible = true;
            Place(divider, 8, bounds.ActionY - 4, width - 16, 4);

            var middle = topOffset + stopsHeight / 2;
            Place(timerRule, width - 84, topOffset + 2, 1, MathF.Max(22, stopsHeight - 4));
            Place(timerLabel, width - 82, middle - 18, 76, 16);
            Place(countdown, width - 82, middle - 1, 76, 24);
            timerLabel.String = view.StartsCountdown ? "距倒计时" : "距开怪";
            timerLabel.TextColor = Muted();
            countdown.TextColor = Accent();
            countdown.FontSize = view.Countdown.Length > 5 ? 14u : 19u;
            countdown.String = countdown.TextTooltip = view.Countdown;

            var buttons = NativeLeaderButtons.Arrange(width - 6, view.Clock);
            var actionY = bounds.ActionY + 1;
            Place(clock, buttons.Padding + 4, actionY, buttons.ClockWidth, 24);
            Place(report, buttons.ReportX + 4, actionY, buttons.ReportWidth, 24);
            Place(sendCoords, buttons.CoordsX + 4, actionY, buttons.CoordsWidth, 24);
            Place(copy, buttons.CopyX + 4, actionY, buttons.CopyWidth, 24);
            Place(sendNext, buttons.NextX + 4, actionY, buttons.NextWidth, 24);
            Place(advance, buttons.AdvanceX + 4, actionY, buttons.AdvanceWidth, 24);
            clock.String = buttons.Clock;
            clock.TextTooltip = view.Clock + "\n设置 ET、LT 或 LT 倒计时时间";
            sendCoords.String = buttons.Coords;
            copy.String = buttons.Copy;
            sendNext.String = buttons.Next;
            advance.String = buttons.Advance;
            NativeUiStyle.StyleButton(clock, enabled: true);
            NativeUiStyle.StyleButton(report, enabled: view.CanReport);
            NativeUiStyle.StyleButton(sendCoords, enabled: view.CanReport);
            NativeUiStyle.StyleButton(copy, enabled: true);
            NativeUiStyle.StyleButton(sendNext, enabled: view.CanNext);
            NativeUiStyle.StyleButton(advance, enabled: true, primary: true);
            SetHints(view);

            undo.IsVisible = view.CanUndo;
            if (view.CanUndo)
            {
                Place(undo, width - 66, bounds.NoticeY + 1, 58, 22);
                NativeUiStyle.StyleButton(undo, enabled: true);
            }
            feedback.IsVisible = view.Feedback.Length > 0;
            if (feedback.IsVisible)
            {
                Place(feedback, 10, bounds.NoticeY + 2, width - (view.CanUndo ? 82 : 20), 20);
                feedback.String = feedback.TextTooltip = view.Feedback;
                feedback.TextColor = NativeUiStyle.TextColor();
            }
            return y + totalHeightActive + 6;
        }
    }
}
