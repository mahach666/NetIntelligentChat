using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    public sealed partial class ChatView
    {
        private StackPanel _goalPanel;
        private readonly StringBuilder _goalAnswer = new StringBuilder();
        private bool _continueGoal;
        private string _goalContext;

        private void UpdateGoal()
        {
            _goalPanel.Children.Clear();
            var goal = _record?.Goal;
            if (goal == null)
                return;
            var state = goal.Done ? Loc.T("Completed") : goal.Running ? Loc.T("In progress") : Loc.T("Paused");
            _goalPanel.Children.Add(new TextBlock
            {
                Text = Loc.T("Goal") + " · " + state + " · " + goal.Turns + "   " + goal.Objective,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = UiKit.Tip(goal.Objective),
                FontSize = Ui.Small, Margin = new Thickness(4, 4, 4, 2),
            }.Themed(TextBlock.ForegroundProperty, "Accent"));
            var buttons = new WrapPanel();
            if (goal.Running)
                buttons.Children.Add(GoalButton(Loc.T("Pause"), StopAnswer));
            else if (!_busy)
            {
                if (!goal.Done)
                    buttons.Children.Add(GoalButton(Loc.T("Resume"), () => Send("/goal resume")));
                buttons.Children.Add(GoalButton(Loc.T("Clear goal"), () => Send("/goal clear")));
            }
            _goalPanel.Children.Add(buttons);
        }

        private static Button GoalButton(string label, Action action)
        {
            var button = new Button { Content = label }.Styled("ChipButton");
            button.Click += (s, e) => action();
            return button;
        }

        private void StopAnswer()
        {
            PauseGoal();
            _session?.CancelTurn();
        }

        private void PauseGoal()
        {
            _continueGoal = false;
            _record?.Goal?.Pause();
            UpdateGoal();
        }

        private void GoalCommand(string command, bool fromInput)
        {
            var value = command.Substring(5).Trim();
            var goal = _record.Goal;
            switch (value.ToLowerInvariant())
            {
                case "":
                case "status":
                    Add(MessageFactory.Notice(goal == null ? "/goal …   ·   /goal status | pause | resume | clear" :
                        goal.Objective + " · " + (goal.Done ? Loc.T("Completed") : goal.Running ? Loc.T("In progress") : Loc.T("Paused")) + " · " + goal.Turns));
                    if (fromInput)
                        _input.Clear();
                    return;
                case "clear":
                    _record.Goal = null;
                    break;
                case "pause":
                    PauseGoal();
                    break;
                default:
                    if (value.Equals("resume", StringComparison.OrdinalIgnoreCase))
                    {
                        if (goal == null || goal.Done)
                        {
                            Add(MessageFactory.Notice("/goal …"));
                            return;
                        }
                    }
                    else
                        goal = new ChatGoal { Objective = value };
                    WithSession(() =>
                    {
                        _record.Goal = goal;
                        _goalContext = _host.Context.Name;
                        goal.Resume();
                        if (fromInput)
                            _input.Clear();
                        SendTurn(command, goal.NextTurn(fromInput ? _attachments : null), fromInput);
                    });
                    return;
            }
            if (fromInput)
                _input.Clear();
            if (_recorder != null)
                _recorder.Save();
            else if (_record.Items.Count > 0)
                RunGuarded(() => _host.History.Save(_record));
            UpdateGoal();
        }

        private void ContinueGoal()
        {
            _continueGoal = false;
            var goal = _record.Goal;
            if (goal?.Running != true || !_host.ContextAllowed || _host.Context.Name != _goalContext ||
                _input.Text.Length != 0 || _attachments.Count != 0 || _loadingFiles || _disposed != 0)
            {
                PauseGoal();
                return;
            }
            SendTurn(Loc.T("Goal") + " · " + (goal.Turns + 1), goal.NextTurn(null), false);
        }
    }
}
