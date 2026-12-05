using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace L528TrackList;

public partial class MainWindow : Window
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int WmExitSizeMove = 0x0232;

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly ScanOrderOption[] OrderOptions =
    {
        new(
            ScanOrderMode.FatDfsFilesFirst,
            "FAT: файлы папки, затем подпапки (DFS)",
            "Основной режим для L-528 (чипы JieLi): сначала аудиофайлы текущей папки в сыром порядке FAT, затем вход в подпапки."),
        new(
            ScanOrderMode.FatDfsEntryOrder,
            "FAT: строго по порядку записей (DFS)",
            "Если в папке лежат и файлы, и подпапки — вход в подпапку выполняется сразу в момент её встречи в таблице FAT."),
        new(
            ScanOrderMode.FatBfs,
            "FAT: по уровням вложенности (BFS)",
            "Сначала сканируется корень, затем все папки первого уровня, затем второго — в сыром порядке FAT."),
        new(
            ScanOrderMode.FatDfsFoldersFirst,
            "FAT: сначала подпапки, затем файлы (DFS)",
            "Вариант прошивки, где при обходе сначала нумеруются вложенные папки, а затем файлы родительской папки.")
    };

    private static readonly PathModeOption[] PathModeOptions =
    {
        new(PathDisplayMode.FullRelativePath, "Полный путь (Папка\\Подпапка\\Файл)"),
        new(PathDisplayMode.ParentAndFileName, "Вышестоящий каталог (Подпапка\\Файл)"),
        new(PathDisplayMode.FileNameOnly, "Только название файла (Файл)")
    };

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _feedbackTimer;
    private HwndSource? _hwndSource;
    private CancellationTokenSource? _scanCts;
    private ScanResult? _currentScan;
    private List<OutputRow> _currentRows = new();
    private string? _manualFolderPath;
    private bool _isInitializing = true;
    private bool _isAutoFittingHeight;

    public MainWindow()
    {
        InitializeComponent();
        Icon = AppIconFactory.CreateWindowIcon();
        _settings = SettingsStore.Load();

        _feedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _feedbackTimer.Tick += FeedbackTimer_Tick;

        InitControlsFromSettings();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private void InitControlsFromSettings()
    {
        OrderModeComboBox.ItemsSource = OrderOptions;
        OrderModeComboBox.SelectedItem = OrderOptions.FirstOrDefault(o => o.Mode == _settings.OrderMode) ?? OrderOptions[0];
        UpdateOrderHint();

        PathModeComboBox.ItemsSource = PathModeOptions;
        PathModeComboBox.SelectedItem = PathModeOptions.FirstOrDefault(o => o.Mode == _settings.PathMode) ?? PathModeOptions[0];

        CompactPrintCheck.IsChecked = _settings.CompactPrint;
        GroupByFolderCheck.IsChecked = _settings.GroupByFolder;
        ShowFileExtensionCheck.IsChecked = _settings.ShowFileExtension;
        CompactShowLastFileCheck.IsChecked = _settings.CompactShowLastFile;
        ShowDurationCheck.IsChecked = _settings.ShowDuration;
        ShowArtistCheck.IsChecked = _settings.ShowArtist;

        ExtMp3Check.IsChecked = _settings.ExtMp3;
        ExtWmaCheck.IsChecked = _settings.ExtWma;
        ExtWavCheck.IsChecked = _settings.ExtWav;
        ExtFlacCheck.IsChecked = _settings.ExtFlac;
        PadZerosCheck.IsChecked = _settings.PadZeros;
        IncludeHiddenCheck.IsChecked = _settings.IncludeHidden;

        PrintPageNumbersCheck.IsChecked = _settings.PrintPageNumbers;
        PrintFolderSeparatorsCheck.IsChecked = _settings.PrintFolderSeparators;
        PrintColumnsComboBox.SelectedIndex = _settings.PrintColumns == 2 ? 1 : 0;

        int fontIdx = _settings.PrintFontSize switch
        {
            <= 8.5 => 0,
            <= 10.2 => 1,
            <= 11.7 => 2,
            _ => 3
        };
        PrintFontSizeComboBox.SelectedIndex = fontIdx;

        if (_settings.ActiveTabIndex == 1)
        {
            TabSettingsBtn.IsChecked = true;
            ListPanel.Visibility = Visibility.Collapsed;
            SettingsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            TabListBtn.IsChecked = true;
            ListPanel.Visibility = Visibility.Visible;
            SettingsPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        WindowPlacementHelper.RestorePosition(this, _settings);

        _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
        _hwndSource?.AddHook(WndProc);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isInitializing = false;
        await RefreshDrivesAndScanAsync(preferredPath: _settings.LastSourcePath);
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _feedbackTimer.Stop();
        _feedbackTimer.Tick -= FeedbackTimer_Tick;

        CancelActiveScan();

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        SourceInitialized -= MainWindow_SourceInitialized;
        Loaded -= MainWindow_Loaded;
        Closed -= MainWindow_Closed;

        WindowPlacementHelper.SavePosition(this, _settings);
        SettingsStore.Save(_settings);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange)
        {
            int evt = wParam.ToInt32();
            if (evt is DbtDeviceArrival or DbtDeviceRemoveComplete)
            {
                Dispatcher.BeginInvoke(async () =>
                {
                    var currentPath = GetSelectedSourcePath();
                    await RefreshDrivesAndScanAsync(currentPath);
                });
            }
        }
        else if (msg == WmExitSizeMove && !_isAutoFittingHeight)
        {
            _settings.HasManualHeight = true;
            WindowPlacementHelper.SavePosition(this, _settings);
            SettingsStore.Save(_settings);
        }

        return IntPtr.Zero;
    }

    private async Task RefreshDrivesAndScanAsync(string? preferredPath)
    {
        var drives = FatAudioScanner.GetAvailableDrives();

        if (!string.IsNullOrWhiteSpace(_manualFolderPath) &&
            FatAudioScanner.IsSafeLocalPath(_manualFolderPath) &&
            Directory.Exists(_manualFolderPath) &&
            !drives.Any(d => string.Equals(d.RootPath, _manualFolderPath, StringComparison.OrdinalIgnoreCase)))
        {
            drives.Insert(0, new DriveOption
            {
                RootPath = _manualFolderPath,
                DisplayName = $"Папка: {_manualFolderPath}",
                FileSystem = GetFileSystemSafe(_manualFolderPath),
                IsRemovable = false
            });
        }

        _isInitializing = true;
        DriveComboBox.ItemsSource = drives;

        DriveOption? toSelect = null;
        if (!string.IsNullOrWhiteSpace(preferredPath))
            toSelect = drives.FirstOrDefault(d => string.Equals(d.RootPath, preferredPath, StringComparison.OrdinalIgnoreCase));

        toSelect ??= drives.FirstOrDefault(d => d.IsRemovable) ?? drives.FirstOrDefault();
        DriveComboBox.SelectedItem = toSelect;
        _isInitializing = false;

        if (toSelect is not null)
        {
            await ScanCurrentSourceAsync(toSelect.RootPath);
        }
        else
        {
            _currentScan = null;
            _currentRows = new List<OutputRow>();
            TracksListBox.ItemsSource = null;
            EmptyListText.Text = "Съёмные диски не обнаружены";
            EmptyListText.Visibility = Visibility.Visible;
            StatusText.Text = "Вставьте флешку или выберите папку вручную";
            FsWarningBanner.Visibility = Visibility.Collapsed;
            SetExportButtonsEnabled(false);
        }
    }

    private async Task ScanCurrentSourceAsync(string sourcePath)
    {
        if (!FatAudioScanner.IsSafeLocalPath(sourcePath) || !Directory.Exists(sourcePath))
        {
            StatusText.Text = "Указанный путь недоступен";
            SetExportButtonsEnabled(false);
            return;
        }

        CancelActiveScan();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        _settings.LastSourcePath = sourcePath;
        StatusText.Text = $"Сканирование {sourcePath}...";
        SetExportButtonsEnabled(false);

        var mode = _settings.OrderMode;
        var extensions = _settings.GetActiveExtensions();
        bool includeHidden = _settings.IncludeHidden;
        bool padZeros = _settings.PadZeros;
        bool readDuration = _settings.ShowDuration;
        bool readArtist = _settings.ShowArtist;

        var progress = new Progress<string>(msg =>
        {
            if (!ct.IsCancellationRequested)
                StatusText.Text = msg;
        });

        try
        {
            var result = await FatAudioScanner.ScanStaAsync(
                sourcePath,
                mode,
                extensions,
                includeHidden,
                padZeros,
                readDuration,
                readArtist,
                progress,
                ct);

            if (ct.IsCancellationRequested)
                return;

            _currentScan = result;

            bool isNtfs = string.Equals(result.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase);
            if (isNtfs)
            {
                FsWarningText.Text = "Файловая система NTFS отдаёт файлы по алфавиту. Приёмник L-528 работает с флешками FAT32/FAT16.";
                FsWarningBanner.Visibility = Visibility.Visible;
            }
            else if (result.TrackLimitReached)
            {
                FsWarningText.Text = "Достигнут безопасный предел сканирования (200 000 файлов). Часть накопителя не вошла в список.";
                FsWarningBanner.Visibility = Visibility.Visible;
            }
            else
            {
                FsWarningBanner.Visibility = Visibility.Collapsed;
            }

            RebuildOutputRows();
        }
        catch (OperationCanceledException)
        {
            // Переключили источник или настройки во время сканирования
        }
        catch (Exception ex)
        {
            _currentScan = null;
            _currentRows = new List<OutputRow>();
            TracksListBox.ItemsSource = null;
            EmptyListText.Text = "Не удалось прочитать накопитель";
            EmptyListText.Visibility = Visibility.Visible;
            StatusText.Text = $"Ошибка: {ex.Message}";
            SetExportButtonsEnabled(false);
        }
    }

    private void RebuildOutputRows()
    {
        if (_currentScan is null)
        {
            _currentRows = new List<OutputRow>();
            TracksListBox.ItemsSource = null;
            SetExportButtonsEnabled(false);
            return;
        }

        _currentRows = TrackCompactor.BuildRows(_currentScan.Tracks, _settings);
        ApplyFilter();

        int trackRowCount = _currentRows.Count(r => !r.IsGroupHeader);
        string countPart = _settings.CompactPrint && trackRowCount != _currentScan.Tracks.Count
            ? $"Строк: {trackRowCount} (из {_currentScan.Tracks.Count})"
            : $"Треков: {_currentScan.Tracks.Count}";

        string durPart = _settings.ShowDuration && _currentScan.TotalDuration is TimeSpan total
            ? $" • {AudioMetadataReader.FormatDuration(total)}"
            : string.Empty;

        string skippedNote = _currentScan.SkippedFolders > 0
            ? $" • пропущено папок: {_currentScan.SkippedFolders}"
            : string.Empty;

        StatusText.Text = $"{countPart}{durPart} • {_currentScan.FileSystem} • {GetOrderShortTitle(_currentScan.Mode)}{skippedNote}";
        SetExportButtonsEnabled(_currentRows.Count > 0);

        if (!_settings.HasManualHeight && TabListBtn.IsChecked == true)
            AutoFitHeight(_currentRows.Count);
    }

    private void ApplyFilter()
    {
        if (_currentScan is null)
        {
            TracksListBox.ItemsSource = null;
            EmptyListText.Text = "Аудиофайлы не найдены";
            EmptyListText.Visibility = Visibility.Visible;
            return;
        }

        var query = SearchBox.Text.Trim();
        var view = TrackCompactor.FilterRows(_currentRows, query);

        TracksListBox.ItemsSource = view;
        if (view.Count == 0)
        {
            EmptyListText.Text = _currentScan.Tracks.Count == 0
                ? "На флешке нет выбранных аудиофайлов"
                : "Нет совпадений по фильтру";
            EmptyListText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyListText.Visibility = Visibility.Collapsed;
        }
    }

    private void AutoFitHeight(int itemCount)
    {
        _isAutoFittingHeight = true;
        try
        {
            double baseChromeDip = 216 + (FsWarningBanner.Visibility == Visibility.Visible ? 42 : 0);
            double rowsHeightDip = Math.Clamp(itemCount, 6, 26) * 26.5 + 16;
            WindowPlacementHelper.FitHeightToContent(this, baseChromeDip + rowsHeightDip);
        }
        finally
        {
            _isAutoFittingHeight = false;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Tab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;

        bool isSettings = TabSettingsBtn.IsChecked == true;
        ListPanel.Visibility = isSettings ? Visibility.Collapsed : Visibility.Visible;
        SettingsPanel.Visibility = isSettings ? Visibility.Visible : Visibility.Collapsed;
        _settings.ActiveTabIndex = isSettings ? 1 : 0;
        SettingsStore.Save(_settings);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDrivesAndScanAsync(GetSelectedSourcePath());
        ShowFeedback("Обновлено");
    }

    private async void DriveComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
            return;

        if (DriveComboBox.SelectedItem is DriveOption drive)
            await ScanCurrentSourceAsync(drive.RootPath);
    }

    private async void BrowseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите флешку или папку с аудиокнигами"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var selected = dialog.FolderName;
        if (!FatAudioScanner.IsSafeLocalPath(selected))
        {
            ShowFeedback("Сетевые UNC-пути не поддерживаются");
            return;
        }

        _manualFolderPath = selected;
        await RefreshDrivesAndScanAsync(selected);
    }

    private void QuickToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
            return;

        _settings.CompactPrint = CompactPrintCheck.IsChecked == true;
        _settings.GroupByFolder = GroupByFolderCheck.IsChecked == true;
        SettingsStore.Save(_settings);
        RebuildOutputRows();
    }

    private void DisplaySetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
            return;

        if (PathModeComboBox.SelectedItem is PathModeOption opt)
            _settings.PathMode = opt.Mode;

        _settings.ShowFileExtension = ShowFileExtensionCheck.IsChecked == true;
        _settings.CompactShowLastFile = CompactShowLastFileCheck.IsChecked == true;

        SettingsStore.Save(_settings);
        RebuildOutputRows();
    }

    private async void MetadataSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
            return;

        _settings.ShowDuration = ShowDurationCheck.IsChecked == true;
        _settings.ShowArtist = ShowArtistCheck.IsChecked == true;
        SettingsStore.Save(_settings);

        bool needRescan = _currentScan is not null &&
                          ((_settings.ShowDuration && !_currentScan.DurationLoaded) ||
                           (_settings.ShowArtist && !_currentScan.ArtistLoaded));

        if (needRescan)
        {
            var path = GetSelectedSourcePath();
            if (!string.IsNullOrWhiteSpace(path))
                await ScanCurrentSourceAsync(path);
        }
        else
        {
            RebuildOutputRows();
        }
    }

    private void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentScan is null || _currentRows.Count == 0)
            return;

        try
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (PrintAndExportService.PrintTracks(_currentScan, _currentRows, _settings, GetOrderShortTitle(_currentScan.Mode), dpi))
                ShowFeedback("Отправлено на печать");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка печати: {ex.Message}";
        }
    }

    private void ExportHtmlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentScan is null || _currentRows.Count == 0)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить список для печати (HTML)",
            Filter = "HTML для печати (*.html)|*.html",
            FileName = BuildDefaultExportName(_currentScan, "html")
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            PrintAndExportService.ExportHtml(dialog.FileName, _currentScan, _currentRows, _settings, GetOrderShortTitle(_currentScan.Mode));
            ShowFeedback("HTML сохранён");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка сохранения HTML: {ex.Message}";
        }
    }

    private void ExportTxtButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentScan is null || _currentRows.Count == 0)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить список (TXT)",
            Filter = "Текстовый файл (*.txt)|*.txt",
            FileName = BuildDefaultExportName(_currentScan, "txt")
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            PrintAndExportService.ExportTxt(dialog.FileName, _currentRows);
            ShowFeedback("TXT сохранён");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Ошибка сохранения TXT: {ex.Message}";
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentRows.Count == 0)
            return;

        try
        {
            Clipboard.SetText(PrintAndExportService.BuildClipboardText(_currentRows));
            ShowFeedback("Скопировано");
        }
        catch
        {
            ShowFeedback("Буфер занят");
        }
    }

    private void CopySelectedLine_Click(object sender, RoutedEventArgs e)
    {
        if (TracksListBox.SelectedItem is not OutputRow row)
            return;

        try
        {
            Clipboard.SetText(row.DisplayLine);
            ShowFeedback("Строка скопирована");
        }
        catch
        {
            ShowFeedback("Буфер занят");
        }
    }

    private void RevealSelectedFile_Click(object sender, RoutedEventArgs e)
    {
        if (TracksListBox.SelectedItem is not OutputRow row)
            return;

        if (!AudioMetadataReader.RevealInExplorer(row.FirstFullPath))
            ShowFeedback("Файл недоступен");
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ApplyFilter();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private async void SettingChanged_Rescan(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
            return;

        if (OrderModeComboBox.SelectedItem is ScanOrderOption opt)
            _settings.OrderMode = opt.Mode;

        UpdateOrderHint();

        bool mp3 = ExtMp3Check.IsChecked == true;
        bool wma = ExtWmaCheck.IsChecked == true;
        bool wav = ExtWavCheck.IsChecked == true;
        bool flac = ExtFlacCheck.IsChecked == true;

        if (!mp3 && !wma && !wav && !flac)
        {
            mp3 = true;
            ExtMp3Check.IsChecked = true;
        }

        _settings.ExtMp3 = mp3;
        _settings.ExtWma = wma;
        _settings.ExtWav = wav;
        _settings.ExtFlac = flac;
        _settings.PadZeros = PadZerosCheck.IsChecked == true;
        _settings.IncludeHidden = IncludeHiddenCheck.IsChecked == true;

        SettingsStore.Save(_settings);

        var path = GetSelectedSourcePath();
        if (!string.IsNullOrWhiteSpace(path))
            await ScanCurrentSourceAsync(path);
    }

    private void PrintSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing)
            return;

        if (PrintColumnsComboBox.SelectedItem is ComboBoxItem colItem &&
            int.TryParse(colItem.Tag?.ToString(), out int cols))
        {
            _settings.PrintColumns = cols;
        }

        if (PrintFontSizeComboBox.SelectedItem is ComboBoxItem fontItem &&
            double.TryParse(fontItem.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double size))
        {
            _settings.PrintFontSize = size;
        }

        _settings.PrintPageNumbers = PrintPageNumbersCheck.IsChecked == true;
        _settings.PrintFolderSeparators = PrintFolderSeparatorsCheck.IsChecked == true;
        SettingsStore.Save(_settings);
    }

    private void UpdateOrderHint()
    {
        if (OrderModeComboBox.SelectedItem is ScanOrderOption opt)
            OrderModeHint.Text = opt.Hint;
    }

    private string? GetSelectedSourcePath() =>
        DriveComboBox.SelectedItem is DriveOption d ? d.RootPath : null;

    private void SetExportButtonsEnabled(bool enabled)
    {
        PrintBtn.IsEnabled = enabled;
        ExportHtmlBtn.IsEnabled = enabled;
        ExportTxtBtn.IsEnabled = enabled;
        CopyBtn.IsEnabled = enabled;
    }

    private void ShowFeedback(string text)
    {
        FeedbackText.Text = text;
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    private void FeedbackTimer_Tick(object? sender, EventArgs e)
    {
        _feedbackTimer.Stop();
        FeedbackText.Text = string.Empty;
    }

    private void CancelActiveScan()
    {
        if (_scanCts is null)
            return;

        _scanCts.Cancel();
        _scanCts.Dispose();
        _scanCts = null;
    }

    private static string GetOrderShortTitle(ScanOrderMode mode) => mode switch
    {
        ScanOrderMode.FatDfsFilesFirst => "FAT DFS (файлы -> папки)",
        ScanOrderMode.FatDfsEntryOrder => "FAT DFS (по записям)",
        ScanOrderMode.FatBfs => "FAT BFS (по уровням)",
        ScanOrderMode.FatDfsFoldersFirst => "FAT DFS (папки -> файлы)",
        _ => "FAT"
    };

    private static string GetFileSystemSafe(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrEmpty(root))
            {
                var di = new DriveInfo(root);
                if (di.IsReady)
                    return di.DriveFormat;
            }
        }
        catch
        {
        }
        return "?";
    }

    private static string BuildDefaultExportName(ScanResult scan, string ext)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safeLabel = string.Concat(scan.VolumeLabel.Where(c => !invalid.Contains(c))).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(safeLabel) || WindowsReservedNames.Contains(safeLabel))
            safeLabel = "USB";
        return $"L528_{safeLabel}_{DateTime.Now:yyyy-MM-dd}.{ext}";
    }
}