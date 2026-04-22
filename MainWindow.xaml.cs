using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using ControlsTextBox = System.Windows.Controls.TextBox;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaBrushes = System.Windows.Media.Brushes;

namespace LoqRgbStudio.Net6;

public partial class MainWindow : Window
{
    private enum QuickMode
    {
        Normal,
        Off,
        White
    }

    private readonly KeyboardService _keyboardService;
    private readonly AppSettings _settings;
    private readonly ObservableCollection<ListItem<NamedColorEntry>> _libraryItems = new();
    private readonly ObservableCollection<ListItem<Preset>> _presetItems = new();
    private readonly DispatcherTimer _applyDebounceTimer;
    private readonly Stack<LightingConfig> _undoStack = new();
    private bool _updatingUi;
    private bool _autoApply;
    private bool _syncAllZones;
    private QuickMode _quickMode;

    public MainWindow()
    {
        _updatingUi = true;
        _settings = SettingsStore.Load();
        _autoApply = _settings.ApplyAutomatically;
        _syncAllZones = _settings.SyncAllZones;
        InitializeComponent();

        _applyDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(130)
        };
        _applyDebounceTimer.Tick += ApplyDebounceTimer_OnTick;

        _keyboardService = new KeyboardService(_settings.Current.Clone());
        _keyboardService.StatusChanged += KeyboardServiceOnStatusChanged;

        ConfigureLists();
        LoadSettingsIntoUi();
        _updatingUi = false;
        UpdateWindowStateButton();
        RefreshVisuals();
        RequestApply(immediate: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _applyDebounceTimer.Stop();
        _keyboardService.Dispose();
        base.OnClosed(e);
    }

    private void ConfigureLists()
    {
        EffectComboBox.ItemsSource = EffectCatalog.All.Select(effect => new EffectOption(
            effect,
            effect.ToLabel(),
            effect.Description(),
            effect.IsHardware() ? "Built-in" : "Animated")).ToList();

        LibraryTargetComboBox.ItemsSource = new List<ListItem<int>>
        {
            new("All zones", -1),
            new("Zone 1", 0),
            new("Zone 2", 1),
            new("Zone 3", 2),
            new("Zone 4", 3),
        };
        LibraryTargetComboBox.DisplayMemberPath = nameof(ListItem<int>.Label);
        LibraryTargetComboBox.SelectedIndex = 0;

        PresetListBox.ItemsSource = _presetItems;
        LibraryListBox.ItemsSource = _libraryItems;

        RefreshPresetItems();
        RefreshLibraryItems();
    }

    private void LoadSettingsIntoUi()
    {
        _updatingUi = true;
        try
        {
            EffectComboBox.SelectedItem = EffectComboBox.Items.Cast<EffectOption>()
                .FirstOrDefault(item => item.Value == _settings.Current.Effect);
            BrightnessSlider.Value = _settings.Current.Brightness;
            SpeedSlider.Value = _settings.Current.Speed;
            PresetNameTextBox.Text = "My preset";

            ZoneHexTextBox1.Text = _settings.Current.ZoneColors[0].ToHex();
            ZoneHexTextBox2.Text = _settings.Current.ZoneColors[1].ToHex();
            ZoneHexTextBox3.Text = _settings.Current.ZoneColors[2].ToHex();
            ZoneHexTextBox4.Text = _settings.Current.ZoneColors[3].ToHex();
            GlobalHexTextBox.Text = _settings.Current.ZoneColors[0].ToHex();
            SyncAllZonesToggleButton.IsChecked = _syncAllZones;
            AutoApplyToggleButton.IsChecked = _autoApply;
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void RefreshVisuals()
    {
        BrightnessValueText.Text = $"Brightness: {BrightnessLabel((int)BrightnessSlider.Value)}";
        SpeedValueText.Text = $"Speed: {SpeedPercent((int)SpeedSlider.Value)}%";
        var effectiveConfig = GetEffectiveConfig();
        var previewColors = EffectCatalog.ApplyBrightness(effectiveConfig.ZoneColors, effectiveConfig.Brightness);
        EffectDescriptionTextBlock.Text = effectiveConfig.Effect.Description();
        QuickModeTextBlock.Text = _quickMode switch
        {
            QuickMode.Off => "Quick mode: RGB output is forced off until you disengage the switch.",
            QuickMode.White => "Quick mode: Keyboard output is locked to white light until you disengage the switch.",
            _ => _autoApply
                ? "Quick mode: Normal. Changes are being applied automatically."
                : "Quick mode: Normal. Changes stay staged until you press Apply Now."
        };

        ApplyZoneVisual(0, previewColors[0], PreviewBorder1, PreviewHex1, ZoneRectangle1, ZoneStatusText1, ZoneHexTextBox1, ZoneCard1);
        ApplyZoneVisual(1, previewColors[1], PreviewBorder2, PreviewHex2, ZoneRectangle2, ZoneStatusText2, ZoneHexTextBox2, ZoneCard2);
        ApplyZoneVisual(2, previewColors[2], PreviewBorder3, PreviewHex3, ZoneRectangle3, ZoneStatusText3, ZoneHexTextBox3, ZoneCard3);
        ApplyZoneVisual(3, previewColors[3], PreviewBorder4, PreviewHex4, ZoneRectangle4, ZoneStatusText4, ZoneHexTextBox4, ZoneCard4);

        ApplyStatus(GlobalHexStatusTextBlock, GlobalHexTextBox.Text);
        ApplyNowButton.IsEnabled = !_autoApply;
        UndoButton.IsEnabled = _undoStack.Count > 0;
    }

    private void ApplyZoneVisual(int index, ZoneColor displayColor, Border previewBorder, TextBlock previewHex,
        System.Windows.Shapes.Rectangle zoneRectangle, TextBlock statusText, ControlsTextBox hexTextBox, Border zoneCard)
    {
        var brush = new SolidColorBrush(displayColor.ToMediaColor());
        var cardStroke = new SolidColorBrush(displayColor.Scale(0.55).ToMediaColor());

        previewBorder.Background = brush;
        previewBorder.BorderBrush = cardStroke;
        previewHex.Text = displayColor.ToHex();
        previewHex.Foreground = IsLight(displayColor.ToMediaColor()) ? MediaBrushes.Black : MediaBrushes.White;
        ((TextBlock)((StackPanel)previewBorder.Child).Children[0]).Foreground = previewHex.Foreground;

        zoneRectangle.Fill = brush;
        zoneRectangle.Stroke = cardStroke;
        zoneRectangle.StrokeThickness = 1;
        zoneCard.BorderBrush = _syncAllZones ? new SolidColorBrush(MediaColor.FromRgb(34, 211, 238)) : cardStroke;

        ApplyStatus(statusText, hexTextBox.Text, index);
    }

    private void ApplyStatus(TextBlock target, string text, int? zoneIndex = null)
    {
        var (message, brush) = DescribeHexState(text);
        target.Text = zoneIndex is null ? message : $"Zone {zoneIndex + 1}: {message}";
        target.Foreground = brush;
        target.Opacity = 1;
    }

    private (string Message, MediaBrush Brush) DescribeHexState(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ("Enter #RRGGBB or #RGB.", new SolidColorBrush(MediaColor.FromRgb(156, 163, 175)));
        }

        var normalized = NormalizeHex(text);
        if (ZoneColor.TryParse(text, out var parsed))
        {
            if (normalized.Length == 3)
            {
                return ($"Shorthand resolves to {parsed.ToHex()}. Press Enter or leave the field to commit it.", new SolidColorBrush(MediaColor.FromRgb(125, 211, 252)));
            }

            if (normalized.Length == 6)
            {
                return ($"Ready as {parsed.ToHex()}.", new SolidColorBrush(MediaColor.FromRgb(74, 222, 128)));
            }
        }

        return normalized.Length < 6
            ? ("Keep typing to complete the hex value.", new SolidColorBrush(MediaColor.FromRgb(156, 163, 175)))
            : ("Invalid hex code.", new SolidColorBrush(MediaColor.FromRgb(251, 113, 133)));
    }

    private void RequestApply(bool immediate = false)
    {
        _settings.SyncAllZones = _syncAllZones;
        _settings.ApplyAutomatically = _autoApply;
        SettingsStore.Save(_settings);
        RefreshVisuals();

        _applyDebounceTimer.Stop();
        if (!_autoApply && !immediate)
        {
            return;
        }

        if (immediate)
        {
            _keyboardService.Apply(GetEffectiveConfig());
            return;
        }

        _applyDebounceTimer.Start();
    }

    private void ApplyDebounceTimer_OnTick(object? sender, EventArgs e)
    {
        _applyDebounceTimer.Stop();
        _keyboardService.Apply(GetEffectiveConfig());
    }

    private LightingConfig GetEffectiveConfig()
    {
        var effective = _settings.Current.Clone();
        if (_quickMode == QuickMode.Off)
        {
            effective.Effect = EffectKind.Static;
            effective.ZoneColors = Enumerable.Repeat(ZoneColor.FromRgb(0, 0, 0), 4).ToArray();
        }
        else if (_quickMode == QuickMode.White)
        {
            effective.Effect = EffectKind.Static;
            effective.ZoneColors = Enumerable.Repeat(ZoneColor.FromRgb(255, 255, 255), 4).ToArray();
        }

        return effective;
    }

    private void CaptureUndoSnapshot(LightingConfig snapshot)
    {
        if (_undoStack.Count == 0 || !ConfigsEqual(_undoStack.Peek(), snapshot))
        {
            _undoStack.Push(snapshot);
        }
    }

    private void SyncEditorFromConfig()
    {
        _updatingUi = true;
        try
        {
            ZoneHexTextBox1.Text = _settings.Current.ZoneColors[0].ToHex();
            ZoneHexTextBox2.Text = _settings.Current.ZoneColors[1].ToHex();
            ZoneHexTextBox3.Text = _settings.Current.ZoneColors[2].ToHex();
            ZoneHexTextBox4.Text = _settings.Current.ZoneColors[3].ToHex();
            GlobalHexTextBox.Text = _settings.Current.ZoneColors[0].ToHex();
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void SetAllZonesFromColor(ZoneColor color, bool immediate = false)
    {
        var before = _settings.Current.Clone();
        if (_settings.Current.ZoneColors.All(existing => existing.Equals(color)))
        {
            RefreshVisuals();
            return;
        }

        CaptureUndoSnapshot(before);
        for (var index = 0; index < 4; index++)
        {
            _settings.Current.ZoneColors[index] = color;
        }

        SyncEditorFromConfig();
        RequestApply(immediate);
    }

    private void SetZoneColor(int index, ZoneColor color, bool immediate = false)
    {
        if (_syncAllZones)
        {
            SetAllZonesFromColor(color, immediate);
            return;
        }

        var before = _settings.Current.Clone();
        if (_settings.Current.ZoneColors[index].Equals(color))
        {
            RefreshVisuals();
            return;
        }

        CaptureUndoSnapshot(before);
        _settings.Current.ZoneColors[index] = color;
        RequestApply(immediate);
    }

    private void CommitZoneHexFromTextBox(ControlsTextBox textBox, bool allowShortHex)
    {
        if (!TryGetZoneIndex(textBox, out var index))
        {
            return;
        }

        if (TryParseCommittedColor(textBox.Text, allowShortHex, out var color))
        {
            SetZoneColor(index, color);
            return;
        }

        RefreshVisuals();
    }

    private void CommitGlobalHex(bool allowShortHex)
    {
        if (TryParseCommittedColor(GlobalHexTextBox.Text, allowShortHex, out var color))
        {
            SetAllZonesFromColor(color);
            return;
        }

        RefreshVisuals();
    }

    private static bool TryGetZoneIndex(FrameworkElement element, out int index)
    {
        index = -1;
        return int.TryParse(element.Tag?.ToString(), out index);
    }

    private static string NormalizeHex(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = input.Trim();
        if (normalized.StartsWith("#", StringComparison.Ordinal))
        {
            normalized = normalized[1..];
        }
        else if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }

        return normalized.Trim();
    }

    private static bool TryParseCommittedColor(string input, bool allowShortHex, out ZoneColor color)
    {
        color = default;
        var normalized = NormalizeHex(input);
        if (normalized.Length == 6)
        {
            return ZoneColor.TryParse(input, out color);
        }

        if (allowShortHex && normalized.Length == 3)
        {
            return ZoneColor.TryParse(input, out color);
        }

        return false;
    }

    private void RefreshLibraryItems()
    {
        _libraryItems.Clear();
        var search = LibrarySearchTextBox?.Text?.Trim() ?? string.Empty;
        foreach (var item in EffectCatalog.NamedColors.Where(entry =>
                     string.IsNullOrWhiteSpace(search)
                     || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || entry.Hex.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            _libraryItems.Add(new ListItem<NamedColorEntry>($"{item.Name}  {item.Hex}", item));
        }
    }

    private void RefreshPresetItems()
    {
        _presetItems.Clear();
        foreach (var preset in _settings.Presets)
        {
            _presetItems.Add(new ListItem<Preset>(preset.Name, preset));
        }
    }

    private void KeyboardServiceOnStatusChanged(object? sender, DeviceStatus status)
    {
        Dispatcher.Invoke(() =>
        {
            ConnectionChip.Background = new SolidColorBrush(status.Connected
                ? MediaColor.FromRgb(20, 83, 45)
                : MediaColor.FromRgb(120, 53, 15));
            ConnectionChip.BorderBrush = new SolidColorBrush(status.Connected
                ? MediaColor.FromRgb(74, 222, 128)
                : MediaColor.FromRgb(245, 158, 11));
            ConnectionChipText.Foreground = status.Connected
                ? new SolidColorBrush(MediaColor.FromRgb(209, 250, 229))
                : new SolidColorBrush(MediaColor.FromRgb(255, 237, 213));
            ConnectionChipText.Text = status.Connected ? "Connected" : "Waiting";
            StatusTextBlock.Text = status.StatusLine;
            ErrorTextBlock.Text = status.LastError ?? string.Empty;
        });
    }

    private void EffectComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || EffectComboBox.SelectedItem is not EffectOption selected)
        {
            return;
        }

        var before = _settings.Current.Clone();
        if (_settings.Current.Effect == selected.Value)
        {
            RefreshVisuals();
            return;
        }

        CaptureUndoSnapshot(before);
        _settings.Current.Effect = selected.Value;
        RequestApply();
    }

    private void BrightnessSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
        {
            return;
        }

        var before = _settings.Current.Clone();
        var value = (int)Math.Round(BrightnessSlider.Value);
        if (_settings.Current.Brightness == value)
        {
            RefreshVisuals();
            return;
        }

        CaptureUndoSnapshot(before);
        _settings.Current.Brightness = value;
        RequestApply();
    }

    private void SpeedSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
        {
            return;
        }

        var before = _settings.Current.Clone();
        var value = (int)Math.Round(SpeedSlider.Value);
        if (_settings.Current.Speed == value)
        {
            RefreshVisuals();
            return;
        }

        CaptureUndoSnapshot(before);
        _settings.Current.Speed = value;
        RequestApply();
    }

    private void ApplyBlackoutButton_OnClick(object sender, RoutedEventArgs e)
    {
        var before = _settings.Current.Clone();
        CaptureUndoSnapshot(before);
        _settings.Current.Effect = EffectKind.Static;
        _settings.Current.ZoneColors = Enumerable.Repeat(ZoneColor.FromRgb(0, 0, 0), 4).ToArray();
        LoadSettingsIntoUi();
        RequestApply(immediate: true);
    }

    private void GlobalHexTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingUi)
        {
            RefreshVisuals();
            return;
        }

        if (TryParseCommittedColor(GlobalHexTextBox.Text, allowShortHex: false, out var color))
        {
            SetAllZonesFromColor(color);
        }
        else
        {
            RefreshVisuals();
        }
    }

    private void GlobalHexTextBox_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        CommitGlobalHex(allowShortHex: true);
    }

    private void ZoneHexTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingUi || sender is not ControlsTextBox textBox)
        {
            RefreshVisuals();
            return;
        }

        if (TryParseCommittedColor(textBox.Text, allowShortHex: false, out var color) && TryGetZoneIndex(textBox, out var index))
        {
            SetZoneColor(index, color);
        }
        else
        {
            RefreshVisuals();
        }
    }

    private void ZoneHexTextBox_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not ControlsTextBox textBox)
        {
            return;
        }

        CommitZoneHexFromTextBox(textBox, allowShortHex: true);
    }

    private void HexTextBox_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (sender == GlobalHexTextBox)
        {
            CommitGlobalHex(allowShortHex: true);
        }
        else if (sender is ControlsTextBox textBox)
        {
            CommitZoneHexFromTextBox(textBox, allowShortHex: true);
        }

        Keyboard.ClearFocus();
    }

    private void PickAllButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!ShowColorDialog(_settings.Current.ZoneColors[0], out var selected))
        {
            return;
        }

        SetAllZonesFromColor(selected, immediate: true);
    }

    private void PickZoneColorButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || !TryGetZoneIndex(element, out var index))
        {
            return;
        }

        if (!ShowColorDialog(_settings.Current.ZoneColors[index], out var selected))
        {
            return;
        }

        SetZoneColor(index, selected, immediate: true);
        SyncEditorFromConfig();
    }

    private static bool ShowColorDialog(ZoneColor initial, out ZoneColor selected)
    {
        using var dialog = new Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(initial.R, initial.G, initial.B)
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK)
        {
            selected = initial;
            return false;
        }

        selected = ZoneColor.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B);
        return true;
    }

    private void CopyMasterButton_OnClick(object sender, RoutedEventArgs e) => CopyTextToClipboard(GlobalHexTextBox.Text);

    private void PasteMasterButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!TryReadClipboardHex(out var hex))
        {
            return;
        }

        GlobalHexTextBox.Text = hex;
        CommitGlobalHex(allowShortHex: true);
    }

    private void CopyZoneColorButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && TryGetZoneIndex(element, out var index))
        {
            CopyTextToClipboard(GetZoneTextBox(index).Text);
        }
    }

    private void PasteZoneColorButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || !TryGetZoneIndex(element, out var index) || !TryReadClipboardHex(out var hex))
        {
            return;
        }

        GetZoneTextBox(index).Text = hex;
        CommitZoneHexFromTextBox(GetZoneTextBox(index), allowShortHex: true);
    }

    private static void CopyTextToClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text.Trim());
        }
        catch
        {
        }
    }

    private static bool TryReadClipboardHex(out string text)
    {
        text = string.Empty;
        try
        {
            if (!System.Windows.Clipboard.ContainsText())
            {
                return false;
            }

            var clipboardText = System.Windows.Clipboard.GetText().Trim();
            if (!ZoneColor.TryParse(clipboardText, out var parsed))
            {
                return false;
            }

            text = parsed.ToHex();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SavePresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        var name = PresetNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var existing = _settings.Presets.FirstOrDefault(preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            _settings.Presets.Add(new Preset { Name = name, Lighting = _settings.Current.Clone() });
        }
        else
        {
            existing.Lighting = _settings.Current.Clone();
        }

        SettingsStore.Save(_settings);
        RefreshPresetItems();
    }

    private void DeletePresetButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (PresetListBox.SelectedItem is not ListItem<Preset> selected)
        {
            return;
        }

        _settings.Presets.Remove(selected.Value);
        SettingsStore.Save(_settings);
        RefreshPresetItems();
    }

    private void PresetListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || PresetListBox.SelectedItem is not ListItem<Preset> selected)
        {
            return;
        }

        var before = _settings.Current.Clone();
        if (ConfigsEqual(before, selected.Value.Lighting))
        {
            RefreshVisuals();
            return;
        }

        CaptureUndoSnapshot(before);
        _settings.Current = selected.Value.Lighting.Clone();
        LoadSettingsIntoUi();
        RequestApply(immediate: true);
    }

    private void LibrarySearchTextBox_OnTextChanged(object sender, TextChangedEventArgs e) => RefreshLibraryItems();
    private void LibraryTargetComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e) { }
    private void LibraryListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private void LibraryListItem_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: ListItem<NamedColorEntry> selected })
        {
            return;
        }

        ApplyLibraryColor(selected.Value.Color);
    }

    private void ApplyLibraryButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (LibraryListBox.SelectedItem is not ListItem<NamedColorEntry> selectedColor)
        {
            return;
        }

        ApplyLibraryColor(selectedColor.Value.Color);
    }

    private void ApplyLibraryColor(ZoneColor color)
    {
        if (LibraryTargetComboBox.SelectedItem is not ListItem<int> target || target.Value < 0)
        {
            SetAllZonesFromColor(color, immediate: true);
            return;
        }

        SetZoneColor(target.Value, color, immediate: true);
        SyncEditorFromConfig();
    }

    private void ReconnectButton_OnClick(object sender, RoutedEventArgs e)
    {
        _keyboardService.Refresh();
    }

    private void MinimizeWindowButton_OnClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void WindowStateButton_OnClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseWindowButton_OnClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void MainWindow_OnStateChanged(object? sender, EventArgs e)
    {
        UpdateWindowStateButton();
    }

    private void SyncAllZonesToggleButton_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        _syncAllZones = true;
        RequestApply();
    }

    private void SyncAllZonesToggleButton_OnUnchecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        _syncAllZones = false;
        RequestApply();
    }

    private void AutoApplyToggleButton_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        _autoApply = true;
        RequestApply(immediate: true);
    }

    private void AutoApplyToggleButton_OnUnchecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        _autoApply = false;
        RequestApply();
    }

    private void ApplyNowButton_OnClick(object sender, RoutedEventArgs e)
    {
        CommitGlobalHex(allowShortHex: true);
        CommitZoneHexFromTextBox(ZoneHexTextBox1, allowShortHex: true);
        CommitZoneHexFromTextBox(ZoneHexTextBox2, allowShortHex: true);
        CommitZoneHexFromTextBox(ZoneHexTextBox3, allowShortHex: true);
        CommitZoneHexFromTextBox(ZoneHexTextBox4, allowShortHex: true);
        RequestApply(immediate: true);
    }

    private void UndoButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        _settings.Current = _undoStack.Pop();
        LoadSettingsIntoUi();
        RequestApply(immediate: _autoApply);
    }

    private void RgbOffToggleButton_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        _quickMode = QuickMode.Off;
        _updatingUi = true;
        WhiteLightToggleButton.IsChecked = false;
        _updatingUi = false;
        RequestApply(immediate: true);
    }

    private void RgbOffToggleButton_OnUnchecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        if (_quickMode == QuickMode.Off)
        {
            _quickMode = QuickMode.Normal;
            RequestApply(immediate: true);
        }
    }

    private void WhiteLightToggleButton_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        _quickMode = QuickMode.White;
        _updatingUi = true;
        RgbOffToggleButton.IsChecked = false;
        _updatingUi = false;
        RequestApply(immediate: true);
    }

    private void WhiteLightToggleButton_OnUnchecked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }

        if (_quickMode == QuickMode.White)
        {
            _quickMode = QuickMode.Normal;
            RequestApply(immediate: true);
        }
    }

    private ControlsTextBox GetZoneTextBox(int index) => index switch
    {
        0 => ZoneHexTextBox1,
        1 => ZoneHexTextBox2,
        2 => ZoneHexTextBox3,
        3 => ZoneHexTextBox4,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    private static bool ConfigsEqual(LightingConfig left, LightingConfig right)
    {
        return left.Effect == right.Effect
               && left.Speed == right.Speed
               && left.Brightness == right.Brightness
               && left.ZoneColors.SequenceEqual(right.ZoneColors);
    }

    private static string BrightnessLabel(int brightness) => brightness switch
    {
        1 => "Low",
        _ => "High"
    };

    private static int SpeedPercent(int speed) => speed switch
    {
        1 => 25,
        2 => 50,
        3 => 75,
        _ => 100
    };

    private void UpdateWindowStateButton()
    {
        if (WindowStateButton is null)
        {
            return;
        }

        WindowStateButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        WindowStateButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    private static bool IsLight(MediaColor color)
    {
        var brightness = ((color.R * 299) + (color.G * 587) + (color.B * 114)) / 1000;
        return brightness > 130;
    }

    private sealed record ListItem<T>(string Label, T Value);
    private sealed record EffectOption(EffectKind Value, string Label, string Caption, string Tag)
    {
        public override string ToString() => Label;
    }
}
