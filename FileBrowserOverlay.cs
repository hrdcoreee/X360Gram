using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Adk360.Controls;
using Adk360.Input;
using Adk360.Platform;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace X360Gram;

enum FileBrowserMode
{
    SaveFolder,
    PickFile,
}

enum AttachmentKind
{
    Photo,
    Video,
    File,
}

sealed class FileBrowserOverlay : Border
{
    const int MaxFatxNameLength = 42;
    const int PageStep = 8;

    static readonly IBrush ScrimBrush = new SolidColorBrush(Color.FromArgb(0xB4, 0x08, 0x0D, 0x14));
    static readonly IBrush DirBadgeBg = new SolidColorBrush(Color.FromArgb(0x38, 0x4E, 0xB8, 0x6E));
    static readonly IBrush PhotoBadgeBg = new SolidColorBrush(Color.FromArgb(0x40, 0x3B, 0x82, 0xF6));
    static readonly IBrush VideoBadgeBg = new SolidColorBrush(Color.FromArgb(0x40, 0xA8, 0x55, 0xF7));
    static readonly IBrush FileBadgeBg = new SolidColorBrush(Color.FromArgb(0x38, 0x64, 0x74, 0x8B));
    static readonly Thickness SelectedBorderThickness = new(2);
    static readonly Thickness NormalBorderThickness = new(1);

    static readonly char[] InvalidFatxChars =
    {
        '\\', '/', ':', '*', '?', '"', '<', '>', '|',
    };

    sealed class EntryItem
    {
        public string Name { get; init; } = "";
        public string FullPath { get; init; } = "";
        public string Meta { get; init; } = "";
        public string Badge { get; init; } = "";
        public IBrush? BadgeBg { get; init; }
        public bool IsParent { get; init; }
        public bool IsDrive { get; init; }
        public bool IsDirectory { get; init; }
        public bool IsReadOnly { get; init; }
        public bool IsDimmedFile { get; init; }
        public Border RowBorder { get; set; } = new();
    }

    readonly Border card = new()
    {
        Width = 860,
        Height = 560,
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(20, 16),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock titleText = new()
    {
        FontSize = 20,
        FontWeight = FontWeight.Bold,
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock subtitleText = new()
    {
        FontSize = 13,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxWidth = 460,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Right,
    };

    readonly Border pathPill = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 7),
    };

    readonly TextBlock pathText = new()
    {
        FontSize = 13,
        FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly VerticalScrollBox listScroll = new();
    readonly StackPanel listPanel = new()
    {
        Spacing = 5,
        Margin = new Thickness(0, 4, 8, 6),
    };

    readonly TextBlock statusText = new()
    {
        FontSize = 13,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };

    readonly ButtonLegend legend = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        FontSize = 13,
    };

    readonly List<EntryItem> entries = new();

    Func<string, string, string, Action<string>, Task>? promptText;
    Action<string, string>? onFolderPicked;
    Action<string>? onFilePicked;
    Action? onClosed;

    FileBrowserMode mode = FileBrowserMode.PickFile;
    string currentDir = "";
    string targetFileName = "";
    string lastSaveDir = "";
    string lastPickDir = "";
    int selectedIndex;
    int loadSeq;
    bool currentDirIsReadOnly;

    public bool IsOpen { get; private set; }

    public FileBrowserOverlay()
    {
        IsVisible = false;
        Background = ScrimBrush;

        var header = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(titleText, Dock.Left);
        DockPanel.SetDock(subtitleText, Dock.Right);
        header.Children.Add(titleText);
        header.Children.Add(subtitleText);

        pathPill.Child = pathText;
        listScroll.Content = listPanel;

        var topStack = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { header, pathPill },
        };

        var footerStack = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { statusText, legend },
        };

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(topStack, 0);
        Grid.SetRow(listScroll, 1);
        Grid.SetRow(footerStack, 2);
        layout.Children.Add(topStack);
        layout.Children.Add(listScroll);
        layout.Children.Add(footerStack);

        card.Child = layout;
        Child = card;

        ApplyTheme();
        ApplyLanguage();
    }

    public void Configure(Func<string, string, string, Action<string>, Task> promptTextFunc)
    {
        promptText = promptTextFunc;
    }

    public void OpenSaveFolder(
        string suggestedFileName,
        string? subtitleOverride,
        Action<string, string> folderPicked,
        Action? closed = null)
    {
        mode = FileBrowserMode.SaveFolder;
        onFolderPicked = folderPicked;
        onFilePicked = null;
        onClosed = closed;
        targetFileName = SanitizeFatxFileName(suggestedFileName, "media", ".bin");
        currentDirIsReadOnly = false;
        statusText.IsVisible = false;
        statusText.Text = "";

        titleText.Text = Loc.T("Сохранить на диск", "Save to disk");
        subtitleText.Text = !string.IsNullOrWhiteSpace(subtitleOverride)
            ? subtitleOverride
            : targetFileName;

        IsOpen = true;
        IsVisible = true;
        ApplyTheme();
        UpdateLegend();

        string startDir = !string.IsNullOrWhiteSpace(lastSaveDir) && IsWritableDrivePath(lastSaveDir) && SafeDirExists(lastSaveDir)
            ? lastSaveDir
            : "";
        _ = LoadLocationAsync(startDir);
    }

    public void OpenPickFile(Action<string> filePicked, Action? closed = null)
    {
        mode = FileBrowserMode.PickFile;
        onFilePicked = filePicked;
        onFolderPicked = null;
        onClosed = closed;
        targetFileName = "";
        currentDirIsReadOnly = false;
        statusText.IsVisible = false;
        statusText.Text = "";

        titleText.Text = Loc.T("Выбрать файл", "Attach file");
        subtitleText.Text = Loc.T("Фото / видео / файл", "Photo / video / file");

        IsOpen = true;
        IsVisible = true;
        ApplyTheme();
        UpdateLegend();

        string startDir = !string.IsNullOrWhiteSpace(lastPickDir) && SafeDirExists(lastPickDir)
            ? lastPickDir
            : "";
        _ = LoadLocationAsync(startDir);
    }

    public void Close()
    {
        if (!IsOpen)
            return;

        loadSeq++;
        IsOpen = false;
        IsVisible = false;
        entries.Clear();
        listPanel.Children.Clear();
        Action? closed = onClosed;
        onClosed = null;
        onFolderPicked = null;
        onFilePicked = null;
        closed?.Invoke();
    }

    public void ApplyTheme()
    {
        ThemePalette p = AppTheme.Current;
        card.Background = p.BgPanel;
        card.BorderBrush = p.BorderSubtle;
        card.BorderThickness = NormalBorderThickness;
        subtitleText.Foreground = p.TextMuted;
        pathPill.Background = p.FieldBg;
        pathPill.BorderBrush = p.BorderSubtle;
        pathPill.BorderThickness = NormalBorderThickness;
        pathText.Foreground = p.Accent;
        statusText.Foreground = p.BadgeWarn;
        legend.Foreground = Brushes.Gainsboro;
        UpdateSelectionVisuals();
    }

    public void ApplyLanguage()
    {
        if (!IsOpen)
            return;

        if (mode == FileBrowserMode.SaveFolder)
            titleText.Text = Loc.T("Сохранить на диск", "Save to disk");
        else
            titleText.Text = Loc.T("Выбрать файл", "Attach file");

        UpdateLegend();
        UpdatePathHeader();
    }

    public void SmoothScrollBy(double delta)
    {
        if (!IsOpen)
            return;
        listScroll.SmoothScrollBy(delta);
    }

    public bool HandleTrigger(GamePadSide side)
    {
        if (!IsOpen || entries.Count == 0)
            return false;

        int delta = side == GamePadSide.Left ? -PageStep : PageStep;
        MoveSelection(delta);
        return true;
    }

    public bool HandleButton(GamePadButton button)
    {
        if (!IsOpen)
            return false;

        switch (button)
        {
            case GamePadButton.DPadUp:
                MoveSelection(-1);
                return true;

            case GamePadButton.DPadDown:
                MoveSelection(+1);
                return true;

            case GamePadButton.LeftShoulder:
                MoveSelection(-PageStep);
                return true;

            case GamePadButton.RightShoulder:
                MoveSelection(+PageStep);
                return true;

            case GamePadButton.A:
                ActivateSelected();
                return true;

            case GamePadButton.B:
                if (!string.IsNullOrEmpty(currentDir))
                    NavigateUp();
                else
                    Close();
                return true;

            case GamePadButton.Y:
                PromptCreateFolder();
                return true;

            case GamePadButton.X:
                if (mode == FileBrowserMode.SaveFolder)
                    PromptRenameFile();
                return true;

            case GamePadButton.Start:
                if (mode == FileBrowserMode.SaveFolder)
                    ConfirmSaveFolder();
                return true;

            default:
                return false;
        }
    }

    void UpdateLegend()
    {
        if (mode == FileBrowserMode.SaveFolder)
        {
            legend.Text = string.IsNullOrEmpty(currentDir)
                ? Loc.T("A Открыть диск   X Имя файла   B Закрыть", "A Open drive   X Filename   B Close")
                : Loc.T("START Сохранить здесь   A Открыть   Y Новая папка   X Имя   B Назад", "START Save here   A Open   Y New folder   X Rename   B Back");
        }
        else
        {
            legend.Text = string.IsNullOrEmpty(currentDir)
                ? Loc.T("A Открыть диск   B Закрыть", "A Open drive   B Close")
                : Loc.T("A Выбрать / открыть   Y Новая папка   LB RB Страница   B Назад", "A Select / open   Y New folder   LB RB Page   B Back");
        }
    }

    void UpdatePathHeader()
    {
        if (string.IsNullOrEmpty(currentDir))
            pathText.Text = Loc.T("Выберите накопитель", "Select a drive");
        else
            pathText.Text = currentDir;
    }

    void SetStatus(string message, bool isError = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            statusText.IsVisible = false;
            statusText.Text = "";
            return;
        }

        ThemePalette p = AppTheme.Current;
        statusText.Text = message;
        statusText.Foreground = isError ? p.BadgeWarn : p.Accent;
        statusText.IsVisible = true;
    }

    void MoveSelection(int delta)
    {
        if (entries.Count == 0)
            return;

        selectedIndex = Math.Clamp(selectedIndex + delta, 0, entries.Count - 1);
        UpdateSelectionVisuals();
        if (selectedIndex >= 0 && selectedIndex < entries.Count)
            listScroll.EnsureChildVisible(entries[selectedIndex].RowBorder, padding: 12);
    }

    void ActivateSelected()
    {
        if (selectedIndex < 0 || selectedIndex >= entries.Count)
            return;

        EntryItem entry = entries[selectedIndex];
        if (entry.IsParent)
        {
            NavigateUp();
            return;
        }

        if (entry.IsDrive || entry.IsDirectory)
        {
            _ = LoadLocationAsync(entry.FullPath, isReadOnly: entry.IsReadOnly);
            return;
        }

        if (mode == FileBrowserMode.PickFile)
        {
            string picked = entry.FullPath;
            lastPickDir = Path.GetDirectoryName(picked) ?? currentDir;
            Action<string>? cb = onFilePicked;
            onClosed = null;
            Close();
            cb?.Invoke(picked);
        }
        else
        {
            SetStatus(Loc.T("Нажмите START, чтобы сохранить в эту папку", "Press START to save in this folder"), isError: false);
        }
    }

    void NavigateUp()
    {
        if (string.IsNullOrEmpty(currentDir))
        {
            Close();
            return;
        }

        string? parent = GetParentDirectory(currentDir);
        if (string.IsNullOrEmpty(parent))
            _ = LoadLocationAsync("");
        else
            _ = LoadLocationAsync(parent, isReadOnly: currentDirIsReadOnly);
    }

    void ConfirmSaveFolder()
    {
        if (string.IsNullOrEmpty(currentDir))
        {
            SetStatus(Loc.T("Сначала откройте диск", "Open a drive first"), isError: true);
            return;
        }

        if (currentDirIsReadOnly || !IsWritableDrivePath(currentDir))
        {
            SetStatus(Loc.T("Этот диск только для чтения", "This drive is read-only"), isError: true);
            return;
        }

        string dir = currentDir;
        string file = string.IsNullOrWhiteSpace(targetFileName) ? "media.bin" : targetFileName;
        lastSaveDir = dir;
        Action<string, string>? cb = onFolderPicked;
        onClosed = null;
        Close();
        cb?.Invoke(dir, file);
    }

    void PromptCreateFolder()
    {
        if (promptText is null)
            return;

        if (string.IsNullOrEmpty(currentDir))
        {
            SetStatus(Loc.T("Сначала откройте диск", "Open a drive first"), isError: true);
            return;
        }

        if (currentDirIsReadOnly || !IsWritableDrivePath(currentDir))
        {
            SetStatus(Loc.T("Нельзя создать папку на этом диске", "Cannot create a folder on this drive"), isError: true);
            return;
        }

        string targetDir = currentDir;
        _ = promptText(
            Loc.T("Новая папка", "New folder"),
            Loc.T("Введите имя папки (до 42 символов)", "Enter folder name (up to 42 chars)"),
            "",
            rawName =>
            {
                string safe = SanitizeFatxFolderName(rawName);
                if (string.IsNullOrEmpty(safe))
                {
                    SetStatus(Loc.T("Некорректное имя папки", "Invalid folder name"), isError: true);
                    return;
                }

                string newPath = Path.Combine(targetDir, safe);
                try
                {
                    Directory.CreateDirectory(newPath);
                    SetStatus(Loc.T($"Создана папка: {safe}", $"Created folder: {safe}"), isError: false);
                    _ = LoadLocationAsync(targetDir, isReadOnly: currentDirIsReadOnly, selectName: safe);
                }
                catch (Exception ex)
                {
                    SetStatus(Loc.T($"Ошибка: {ex.Message}", $"Error: {ex.Message}"), isError: true);
                }
            });
    }

    void PromptRenameFile()
    {
        if (promptText is null)
            return;

        string currentExt = Path.GetExtension(targetFileName);
        _ = promptText(
            Loc.T("Имя файла", "Filename"),
            Loc.T("Введите имя файла (до 42 символов)", "Enter filename (up to 42 chars)"),
            targetFileName,
            rawName =>
            {
                if (string.IsNullOrWhiteSpace(rawName))
                    return;

                string candidate = rawName.Trim();
                if (!string.IsNullOrEmpty(currentExt) && string.IsNullOrEmpty(Path.GetExtension(candidate)))
                    candidate += currentExt;

                targetFileName = SanitizeFatxFileName(candidate, "media", string.IsNullOrEmpty(currentExt) ? ".bin" : currentExt);
                subtitleText.Text = targetFileName;
                SetStatus(Loc.T($"Имя файла: {targetFileName}", $"Filename: {targetFileName}"), isError: false);
            });
    }

    async Task LoadLocationAsync(string dirPath, bool isReadOnly = false, string? selectName = null)
    {
        int seq = ++loadSeq;
        currentDir = dirPath;
        currentDirIsReadOnly = isReadOnly;
        UpdatePathHeader();
        UpdateLegend();

        entries.Clear();
        listPanel.Children.Clear();
        listPanel.Children.Add(new TextBlock
        {
            Text = Loc.T("Загрузка...", "Loading..."),
            FontSize = 15,
            Foreground = AppTheme.Current.TextMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
        });

        List<EntryItem> loaded;
        string? error = null;
        try
        {
            loaded = await Task.Run(() => string.IsNullOrEmpty(dirPath)
                ? EnumerateRoots(mode)
                : EnumerateDirectory(dirPath, mode, isReadOnly));
        }
        catch (Exception ex)
        {
            loaded = new List<EntryItem>();
            if (!string.IsNullOrEmpty(dirPath))
            {
                loaded.Add(new EntryItem
                {
                    Name = "..",
                    Meta = Loc.T("Назад к дискам", "Back to drives"),
                    IsParent = true,
                });
            }
            error = ex.Message;
        }

        if (seq != loadSeq || !IsOpen)
            return;

        entries.Clear();
        entries.AddRange(loaded);

        selectedIndex = 0;
        if (!string.IsNullOrEmpty(selectName))
        {
            int found = entries.FindIndex(e => string.Equals(e.Name, selectName, StringComparison.OrdinalIgnoreCase));
            if (found >= 0)
                selectedIndex = found;
        }

        RenderEntries();
        listScroll.ScrollToTop();
        if (selectedIndex > 0 && selectedIndex < entries.Count)
            listScroll.EnsureChildVisible(entries[selectedIndex].RowBorder, padding: 12);

        if (!string.IsNullOrEmpty(error))
            SetStatus(Loc.T($"Ошибка чтения: {error}", $"Read error: {error}"), isError: true);
    }

    static List<EntryItem> EnumerateRoots(FileBrowserMode browserMode)
    {
        var result = new List<EntryItem>();

        if (!XboxApp.IsDesktop)
        {
            var consoleRoots = new List<(string Path, string Label, bool ReadOnly)>
            {
                ("/hdd:/", Loc.T("Жёсткий диск (hdd:)", "Hard Drive (hdd:)"), false),
                ("/usb0:/", "USB 0 (usb0:)", false),
                ("/usb1:/", "USB 1 (usb1:)", false),
                ("/usb2:/", "USB 2 (usb2:)", false),
                ("/game:/", Loc.T("Папка приложения (game:)", "App Folder (game:)"), false),
                ("/mu0:/", Loc.T("Карта памяти 0 (mu0:)", "Memory Unit 0 (mu0:)"), false),
                ("/mu1:/", Loc.T("Карта памяти 1 (mu1:)", "Memory Unit 1 (mu1:)"), false),
            };
            if (browserMode == FileBrowserMode.PickFile)
                consoleRoots.Add(("/dvd:/", Loc.T("Диск DVD (dvd:)", "DVD Disc (dvd:)"), true));

            bool foundUsb0 = false;
            for (int i = 0; i < consoleRoots.Count; i++)
            {
                var root = consoleRoots[i];
                if (!SafeDirExists(root.Path))
                    continue;
                if (root.Path == "/usb0:/")
                    foundUsb0 = true;

                result.Add(new EntryItem
                {
                    Name = root.Label,
                    FullPath = root.Path,
                    Meta = FormatDriveMeta(root.Path, root.ReadOnly),
                    Badge = root.ReadOnly ? "RO" : "DRIVE",
                    BadgeBg = DirBadgeBg,
                    IsDrive = true,
                    IsDirectory = true,
                    IsReadOnly = root.ReadOnly,
                });
            }

            if (!foundUsb0 && SafeDirExists("/usb:/"))
            {
                result.Add(new EntryItem
                {
                    Name = "USB (usb:)",
                    FullPath = "/usb:/",
                    Meta = FormatDriveMeta("/usb:/", false),
                    Badge = "DRIVE",
                    BadgeBg = DirBadgeBg,
                    IsDrive = true,
                    IsDirectory = true,
                });
            }
        }
        else
        {
            string baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrEmpty(baseDir) && SafeDirExists(baseDir))
            {
                result.Add(new EntryItem
                {
                    Name = Loc.T("Папка приложения", "App Folder"),
                    FullPath = baseDir,
                    Meta = baseDir,
                    Badge = "APP",
                    BadgeBg = DirBadgeBg,
                    IsDrive = true,
                    IsDirectory = true,
                });
            }

            string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(userHome))
            {
                string downloads = Path.Combine(userHome, "Downloads");
                if (SafeDirExists(downloads))
                {
                    result.Add(new EntryItem
                    {
                        Name = Loc.T("Загрузки (Downloads)", "Downloads"),
                        FullPath = downloads,
                        Meta = downloads,
                        Badge = "DIR",
                        BadgeBg = DirBadgeBg,
                        IsDrive = true,
                        IsDirectory = true,
                    });
                }

                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desktop) && SafeDirExists(desktop))
                {
                    result.Add(new EntryItem
                    {
                        Name = Loc.T("Рабочий стол (Desktop)", "Desktop"),
                        FullPath = desktop,
                        Meta = desktop,
                        Badge = "DIR",
                        BadgeBg = DirBadgeBg,
                        IsDrive = true,
                        IsDirectory = true,
                    });
                }
            }

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady)
                        continue;
                    string label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? drive.Name
                        : $"{drive.VolumeLabel} ({drive.Name})";
                    result.Add(new EntryItem
                    {
                        Name = label,
                        FullPath = drive.RootDirectory.FullName,
                        Meta = FormatFreeSpace(drive.AvailableFreeSpace),
                        Badge = "DRIVE",
                        BadgeBg = DirBadgeBg,
                        IsDrive = true,
                        IsDirectory = true,
                    });
                }
                catch
                {
                }
            }
        }

        return result;
    }

    static List<EntryItem> EnumerateDirectory(string dirPath, FileBrowserMode browserMode, bool isReadOnly)
    {
        var result = new List<EntryItem>();
        string? parent = GetParentDirectory(dirPath);
        result.Add(new EntryItem
        {
            Name = "..",
            Meta = string.IsNullOrEmpty(parent)
                ? Loc.T("Назад к дискам", "Back to drives")
                : Loc.T("Уровень выше", "Up one level"),
            IsParent = true,
        });

        var dirPaths = Directory.GetDirectories(dirPath);
        Array.Sort(dirPaths, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < dirPaths.Length; i++)
        {
            string d = dirPaths[i];
            string name = GetLeafName(d);
            if (string.IsNullOrEmpty(name))
                continue;
            result.Add(new EntryItem
            {
                Name = name,
                FullPath = d,
                Badge = "DIR",
                BadgeBg = DirBadgeBg,
                IsDirectory = true,
                IsReadOnly = isReadOnly,
            });
        }

        var filePaths = Directory.GetFiles(dirPath);
        Array.Sort(filePaths, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < filePaths.Length; i++)
        {
            string f = filePaths[i];
            string name = GetLeafName(f);
            if (string.IsNullOrEmpty(name))
                continue;

            long size = 0;
            try { size = new FileInfo(f).Length; } catch { }
            var (kind, _) = ClassifyAttachment(f);
            (string badge, IBrush badgeBg) = kind switch
            {
                AttachmentKind.Photo => (Loc.T("ФОТО", "PHOTO"), PhotoBadgeBg),
                AttachmentKind.Video => (Loc.T("ВИДЕО", "VIDEO"), VideoBadgeBg),
                _ => (Loc.T("ФАЙЛ", "FILE"), FileBadgeBg),
            };

            result.Add(new EntryItem
            {
                Name = name,
                FullPath = f,
                Meta = FormatFileSize(size),
                Badge = badge,
                BadgeBg = badgeBg,
                IsDimmedFile = browserMode == FileBrowserMode.SaveFolder,
            });
        }

        return result;
    }

    void RenderEntries()
    {
        ThemePalette p = AppTheme.Current;
        listPanel.Children.Clear();

        if (entries.Count == 0)
        {
            listPanel.Children.Add(new TextBlock
            {
                Text = Loc.T("Нет доступных накопителей", "No storage drives found"),
                FontSize = 15,
                Foreground = p.TextMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 28, 0, 0),
            });
            return;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            EntryItem item = entries[i];
            var rowDock = new DockPanel { LastChildFill = true };

            if (!string.IsNullOrEmpty(item.Meta))
            {
                var metaBlock = new TextBlock
                {
                    Text = item.Meta,
                    FontSize = AppTheme.Fs(12),
                    Foreground = p.TextMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0),
                };
                DockPanel.SetDock(metaBlock, Dock.Right);
                rowDock.Children.Add(metaBlock);
            }

            if (!string.IsNullOrEmpty(item.Badge))
            {
                var badgeText = new TextBlock
                {
                    Text = item.Badge,
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                };
                var badgeBorder = new Border
                {
                    Background = item.BadgeBg ?? FileBadgeBg,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 46,
                    Child = badgeText,
                };
                badgeText.HorizontalAlignment = HorizontalAlignment.Center;
                DockPanel.SetDock(badgeBorder, Dock.Left);
                rowDock.Children.Add(badgeBorder);
            }

            var nameBlock = new TextBlock
            {
                Text = item.Name,
                FontSize = AppTheme.Fs(15),
                FontWeight = item.IsDirectory || item.IsDrive || item.IsParent ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = item.IsDimmedFile ? p.TextMuted : Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            rowDock.Children.Add(nameBlock);

            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8),
                Opacity = item.IsDimmedFile ? 0.65 : 1.0,
                Child = rowDock,
            };
            item.RowBorder = border;
            listPanel.Children.Add(border);
        }

        UpdateSelectionVisuals();
    }

    void UpdateSelectionVisuals()
    {
        ThemePalette p = AppTheme.Current;
        for (int i = 0; i < entries.Count; i++)
        {
            EntryItem item = entries[i];
            bool selected = i == selectedIndex;
            item.RowBorder.Background = selected ? p.FieldFocusedBg : p.FieldBg;
            item.RowBorder.BorderBrush = selected ? p.Accent : p.BorderSubtle;
            item.RowBorder.BorderThickness = selected ? SelectedBorderThickness : NormalBorderThickness;
        }
    }

    static bool SafeDirExists(string path)
    {
        try { return Directory.Exists(path); }
        catch { return false; }
    }

    static bool IsWritableDrivePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string norm = path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (norm.StartsWith("dvd:"))
            return false;
        return true;
    }

    static string FormatDriveMeta(string path, bool isReadOnly)
    {
        if (isReadOnly)
            return Loc.T("Только чтение", "Read-only");
        try
        {
            long free = new DriveInfo(path).AvailableFreeSpace;
            return FormatFreeSpace(free);
        }
        catch
        {
            return "";
        }
    }

    static string FormatFreeSpace(long bytes)
    {
        if (bytes <= 0)
            return "";
        return Loc.T($"Свободно {FormatFileSize(bytes)}", $"{FormatFileSize(bytes)} free");
    }

    static string GetLeafName(string fullPath)
    {
        string trimmed = fullPath.TrimEnd('/', '\\');
        int sep = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        return sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
    }

    static string? GetParentDirectory(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return null;

        string normalized = dirPath.Replace('\\', '/').TrimEnd('/');
        if (normalized.EndsWith(':'))
            return null;

        if (!XboxApp.IsDesktop)
        {
            string noLead = normalized.TrimStart('/');
            int colon = noLead.IndexOf(':');
            if (colon >= 0)
            {
                string rest = noLead[(colon + 1)..].Trim('/');
                if (string.IsNullOrEmpty(rest))
                    return null;

                int slash = rest.LastIndexOf('/');
                if (slash < 0)
                    return $"/{noLead[..(colon + 1)]}/";
                return $"/{noLead[..(colon + 1)]}/{rest[..slash]}";
            }
        }

        try
        {
            DirectoryInfo? parent = Directory.GetParent(dirPath.TrimEnd('/', '\\'));
            return parent?.FullName;
        }
        catch
        {
            return null;
        }
    }

    public static (AttachmentKind Kind, string MimeType) ClassifyAttachment(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => (AttachmentKind.Photo, "image/jpeg"),
            ".png" => (AttachmentKind.Photo, "image/png"),
            ".webp" => (AttachmentKind.Photo, "image/webp"),
            ".bmp" => (AttachmentKind.Photo, "image/bmp"),

            ".mp4" or ".m4v" => (AttachmentKind.Video, "video/mp4"),
            ".mov" => (AttachmentKind.Video, "video/quicktime"),
            ".mkv" => (AttachmentKind.Video, "video/x-matroska"),
            ".avi" => (AttachmentKind.Video, "video/x-msvideo"),
            ".webm" => (AttachmentKind.Video, "video/webm"),
            ".3gp" => (AttachmentKind.Video, "video/3gpp"),

            ".gif" => (AttachmentKind.File, "image/gif"),
            ".mp3" => (AttachmentKind.File, "audio/mpeg"),
            ".ogg" or ".oga" => (AttachmentKind.File, "audio/ogg"),
            ".wav" => (AttachmentKind.File, "audio/wav"),
            ".flac" => (AttachmentKind.File, "audio/flac"),
            ".m4a" => (AttachmentKind.File, "audio/mp4"),
            ".pdf" => (AttachmentKind.File, "application/pdf"),
            ".zip" => (AttachmentKind.File, "application/zip"),
            ".7z" => (AttachmentKind.File, "application/x-7z-compressed"),
            ".rar" => (AttachmentKind.File, "application/vnd.rar"),
            ".txt" or ".log" or ".json" or ".xml" or ".md" or ".csv" => (AttachmentKind.File, "text/plain"),
            _ => (AttachmentKind.File, "application/octet-stream"),
        };
    }

    public static string SanitizeFatxFileName(string? rawName, string fallbackBase, string fallbackExt)
    {
        string safeExt = SanitizeRawSegment(fallbackExt);
        if (!string.IsNullOrEmpty(safeExt) && !safeExt.StartsWith('.'))
            safeExt = "." + safeExt;
        if (safeExt.Length > 10)
            safeExt = safeExt[..10];

        string cleaned = SanitizeRawSegment(rawName);
        if (string.IsNullOrEmpty(cleaned))
        {
            string basePart = SanitizeRawSegment(fallbackBase);
            if (string.IsNullOrEmpty(basePart))
                basePart = "file";
            cleaned = basePart + safeExt;
        }

        string ext = Path.GetExtension(cleaned);
        string nameNoExt = Path.GetFileNameWithoutExtension(cleaned);
        if (string.IsNullOrEmpty(ext))
            ext = safeExt;
        if (ext.Length > 10)
            ext = ext[..10];

        nameNoExt = nameNoExt.Trim('.', ' ');
        if (string.IsNullOrEmpty(nameNoExt))
        {
            nameNoExt = SanitizeRawSegment(fallbackBase);
            if (string.IsNullOrEmpty(nameNoExt))
                nameNoExt = "file";
        }

        int maxBase = Math.Max(1, MaxFatxNameLength - ext.Length);
        if (nameNoExt.Length > maxBase)
            nameNoExt = nameNoExt[..maxBase].TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(nameNoExt))
            nameNoExt = "file";

        return nameNoExt + ext;
    }

    public static string SanitizeFatxFolderName(string? rawName)
    {
        string cleaned = SanitizeRawSegment(rawName).Trim('.', ' ');
        if (string.IsNullOrEmpty(cleaned))
            return "";
        if (cleaned.Length > MaxFatxNameLength)
            cleaned = cleaned[..MaxFatxNameLength].TrimEnd('.', ' ');
        return cleaned;
    }

    public static string EnsureUniquePath(string dir, string fileName)
    {
        string safeName = SanitizeFatxFileName(fileName, "file", Path.GetExtension(fileName));
        string candidate = Path.Combine(dir, safeName);
        if (!File.Exists(candidate))
            return candidate;

        string ext = Path.GetExtension(safeName);
        string baseName = Path.GetFileNameWithoutExtension(safeName);
        for (int i = 1; i < 1000; i++)
        {
            string suffix = $"_{i}";
            int maxBase = Math.Max(1, MaxFatxNameLength - ext.Length - suffix.Length);
            string trimmedBase = baseName.Length > maxBase ? baseName[..maxBase].TrimEnd('.', ' ') : baseName;
            if (string.IsNullOrEmpty(trimmedBase))
                trimmedBase = "f";
            string numbered = trimmedBase + suffix + ext;
            candidate = Path.Combine(dir, numbered);
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(dir, $"f_{DateTime.UtcNow.Ticks & 0xFFFFFF:x}{ext}");
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0)
            bytes = 0;
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{(bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)} KB";
        if (bytes < 1024L * 1024 * 1024)
            return $"{(bytes / (1024.0 * 1024.0)).ToString("0.#", CultureInfo.InvariantCulture)} MB";
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.##", CultureInfo.InvariantCulture)} GB";
    }

    static string SanitizeRawSegment(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "";

        var sb = new StringBuilder(input.Length);
        foreach (char ch in input.Trim())
        {
            if (ch < 0x20 || char.IsSurrogate(ch) || Array.IndexOf(InvalidFatxChars, ch) >= 0)
                continue;
            sb.Append(ch);
        }

        return sb.ToString().Trim('.', ' ');
    }
}
