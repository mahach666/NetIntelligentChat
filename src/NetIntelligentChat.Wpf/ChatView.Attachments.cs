using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    public sealed partial class ChatView
    {
        private readonly List<ChatAttachment> _attachments = new List<ChatAttachment>();
        private WrapPanel _filePanel;
        private bool _loadingFiles;
        private StackPanel _pathsPanel;
        private TextBox _pathInput;

        private bool EnteringPaths => _pathsPanel?.Visibility == Visibility.Visible;

        private FrameworkElement BuildPathInput()
        {
            _pathsPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
            var label = Loc.T("Full paths, one per line or in double quotes");
            _pathsPanel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small });
            _pathInput = new TextBox
            {
                AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.Wrap, Height = 100, Margin = new Thickness(0, 6, 0, 6),
            };
            AutomationProperties.SetName(_pathInput, label);
            AutomationProperties.SetAutomationId(_pathInput, "AttachmentPaths");
            _pathsPanel.Children.Add(_pathInput);
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = Loc.T("Cancel"), Margin = new Thickness(0, 0, 6, 0) };
            var add = new Button { Content = Loc.T("Attach files") }.Styled("PrimaryButton");
            cancel.Click += (s, e) => ClosePathInput();
            add.Click += (s, e) =>
            {
                try
                {
                    var files = AttachmentReader.ParsePaths(_pathInput.Text);
                    ClosePathInput();
                    _ = LoadFilesAsync(files);
                }
                catch (InvalidDataException ex)
                {
                    Add(MessageFactory.Error(ex.Message));
                    _pathInput.Focus();
                }
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(add);
            _pathsPanel.Children.Add(buttons);
            return _pathsPanel;
        }

        private void ClosePathInput()
        {
            if (!EnteringPaths)
                return;
            _pathInput.Clear();
            _pathsPanel.Visibility = Visibility.Collapsed;
            UpdateSendEnabled();
            _input.Focus();
        }

        private void AddComposerActions(Panel chips)
        {
            var attach = ActionChip("clip", "Attach", Loc.T("Attach files"));
            var menu = UiKit.Menu();
            menu.PlacementTarget = attach;
            menu.Placement = PlacementMode.Top;
            menu.Items.Add(UiKit.MenuItem(Loc.T("Browse…"), (s, e) => RunGuarded(() =>
            {
                var dialog = new OpenFileDialog
                {
                    Title = Loc.T("Attach files"), Multiselect = true,
                    Filter = Loc.T("Attach files") + "|" + AttachmentReader.Types,
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                    _ = LoadFilesAsync(dialog.FileNames);
            })));
            menu.Items.Add(UiKit.MenuItem(Loc.T("Paste file paths…"), (s, e) => RunGuarded(() =>
            {
                _pathsPanel.Visibility = Visibility.Visible;
                _pathInput.Focus();
                UpdateSendEnabled();
            })));
            attach.Click += (s, e) =>
            {
                if (EnteringPaths)
                    _pathInput.Focus();
                else if (!FilesLocked)
                    menu.IsOpen = true;
            };
            chips.Children.Add(attach);
            var goal = ActionChip("flag", "Goal", Loc.T("Goal") + " · /goal");
            goal.Click += (s, e) =>
            {
                if (!_input.Text.StartsWith("/goal ", StringComparison.OrdinalIgnoreCase))
                    _input.Text = "/goal " + _input.Text;
                _input.CaretIndex = _input.Text.Length;
                _input.Focus();
            };
            chips.Children.Add(goal);
            _input.PreviewKeyDown += (s, e) =>
            {
                if ((e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) ||
                    (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift))
                    RunGuarded(() => e.Handled = PasteFiles(Clipboard.GetDataObject()));
            };
        }

        private static Button ActionChip(string icon, string id, string label)
        {
            var button = new Button { Content = Icons.Create(icon, 16, "Muted"), ToolTip = UiKit.Tip(label) }.Styled("ChipButton");
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, id);
            return button;
        }

        /// <summary>No new files now: others are being read, or a message with the present ones is about to be sent.</summary>
        private bool FilesLocked => _loadingFiles || _preparing;

        private void InstallDropHandlers()
        {
            AllowDrop = true;
            PreviewDragOver += (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                    return;
                e.Effects = FilesLocked || EnteringPaths ? DragDropEffects.None : e.AllowedEffects & DragDropEffects.Copy;
                e.Handled = true;
            };
            PreviewDrop += (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                    return;
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                if (!FilesLocked && !EnteringPaths && (e.AllowedEffects & DragDropEffects.Copy) != 0)
                    RunGuarded(() => { if (PasteFiles(e.Data)) e.Effects = DragDropEffects.Copy; });
            };
        }

        internal bool PasteFiles(IDataObject data)
        {
            if (data == null)
                return false;
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
                _ = LoadFilesAsync(files);
            else if (!data.GetDataPresent(DataFormats.UnicodeText) && data.GetDataPresent(DataFormats.Bitmap)
                && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
                _ = LoadFilesAsync(Array.Empty<string>(), bitmap);
            else
                return false;
            return true;
        }

        internal async Task LoadFilesAsync(string[] files, BitmapSource bitmap = null)
        {
            if (FilesLocked || EnteringPaths)
                return;
            _loadingFiles = true;
            var generation = _generation;
            UpdateSendEnabled();
            SetStatus(Loc.T("Loading files…"));
            var additions = new List<ChatAttachment>();
            try
            {
                if (files.Length + _attachments.Count + (bitmap == null ? 0 : 1) > AttachmentReader.MaxFiles)
                    throw AttachmentReader.Limit();
                if (bitmap != null)
                {
                    if (!bitmap.IsFrozen && bitmap.CanFreeze)
                        bitmap.Freeze();
                    var png = bitmap.IsFrozen ? await Task.Run(() => AttachmentReader.Encode(bitmap)) : AttachmentReader.Encode(bitmap);
                    additions.Add(await Task.Run(() => AttachmentReader.ImageAsync("Clipboard.png", png)));
                }
                foreach (var path in files)
                {
                    if (generation != _generation || _disposed != 0)
                        return;
                    var name = Path.GetFileName(path);
                    var bytes = await Task.Run(() => AttachmentReader.ReadFile(path));
                    if (generation != _generation || _disposed != 0)
                        return;
#if NIC_WINDOWS_DOCUMENTS
                    if (Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        var count = await Task.Run(() => WindowsDocument.PageCount(bytes));
                        var range = await _ui.InvokeAsync(() => generation != _generation || _disposed != 0 ? null :
                            count == 1 ? "1" : TextPrompt.Ask(OwnerWindow(), name,
                                Loc.F("PDF pages (1–{0}), e.g. 1-3", count), "1", _host.SettingsOwnerHandle));
                        if (range == null)
                            return;
                        var parts = range.Split('-');
                        if (parts.Length > 2 || !int.TryParse(parts[0], out var first) ||
                            !int.TryParse(parts[parts.Length - 1], out var last))
                            throw new InvalidDataException(Loc.F("PDF pages (1–{0}), e.g. 1-3", count));
                        additions.AddRange(await Task.Run(() => WindowsDocument.PagesAsync(name, bytes, first, last)));
                    }
                    else
#endif
                        additions.Add(await Task.Run(() => AttachmentReader.DecodeAsync(name, bytes)));
                    AttachmentReader.Validate(additions);
                }
                await _ui.InvokeAsync(() =>
                {
                    if (generation != _generation || _disposed != 0)
                        return;
                    AttachmentReader.Validate(_attachments.Concat(additions));
                    _attachments.AddRange(additions);
                    RenderFiles();
                    SetStatus(IdleHint);
                    _input.Focus();
                });
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    if (generation == _generation)
                        Add(MessageFactory.Error(Loc.T("Attach files") + " · " + ex.Message));
                });
            }
            finally
            {
                await _ui.InvokeAsync(() =>
                {
                    if (generation != _generation || _disposed != 0)
                        return;
                    _loadingFiles = false;
                    UpdateSendEnabled();
                    if (_status.Text == Loc.T("Loading files…"))
                        SetStatus(IdleHint);
                });
            }
        }

        private void RenderFiles()
        {
            _filePanel.Children.Clear();
            foreach (var file in _attachments)
            {
                var caption = file.Name + (string.IsNullOrWhiteSpace(file.Text) ? " · " + Loc.T("Image only") :
                    file.Text.StartsWith("OCR\n", StringComparison.Ordinal) ? " · OCR" : "");
                var text = new TextBlock { Text = caption + "  ×", TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, FontSize = Ui.Small };
                var remove = new Button { Content = text, ToolTip = UiKit.Tip(Loc.T("Remove attachment") + " · " + caption) }.Styled("ChipButton");
                AutomationProperties.SetName(remove, Loc.T("Remove attachment") + " " + caption);
                remove.Click += (s, e) =>
                {
                    _attachments.Remove(file);
                    RenderFiles();
                    UpdateSendEnabled();
                };
                _filePanel.Children.Add(remove);
            }
        }
    }
}
