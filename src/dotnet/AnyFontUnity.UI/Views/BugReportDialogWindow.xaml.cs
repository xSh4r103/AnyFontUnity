using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using AnyFontUnity.UI.Localization;
using AnyFontUnity.UI.ViewModels;

namespace AnyFontUnity.UI.Views;

/// <summary>
/// Captures user-authored bug report fields and optional game selection before saving a portable .txt report.
/// </summary>
public sealed record BugReportDraft(
    string Title,
    string Category,
    string Description,
    bool AttachGameInfo,
    GameItemViewModel? SelectedGame);

public partial class BugReportDialogWindow : Window, INotifyPropertyChanged
{
    private string _reportTitle = string.Empty;
    private string _selectedCategory;
    private string _description = string.Empty;
    private bool _attachGameInfo;
    private GameItemViewModel? _selectedGame;

    public BugReportDialogWindow(IReadOnlyList<GameItemViewModel> availableGames, GameItemViewModel? preferredGame)
    {
        LocalizationService loc = LocalizationService.Instance;
        Categories =
        [
            loc.Get("BugReport.Category.FontDisplay"),
            loc.Get("BugReport.Category.FontScan"),
            loc.Get("BugReport.Category.ImageReplace"),
            loc.Get("BugReport.Category.GameCrash"),
            loc.Get("BugReport.Category.ToolUi"),
            loc.Get("BugReport.Category.Other")
        ];
        _selectedCategory = Categories[0];

        AvailableGames = availableGames ?? [];
        _selectedGame = preferredGame is not null && AvailableGames.Contains(preferredGame)
            ? preferredGame
            : AvailableGames.FirstOrDefault();

        InitializeComponent();
        DataContext = this;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<string> Categories { get; }
    public IReadOnlyList<GameItemViewModel> AvailableGames { get; }

    public string ReportTitle
    {
        get => _reportTitle;
        set
        {
            if (!string.Equals(_reportTitle, value, StringComparison.Ordinal))
            {
                _reportTitle = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (!string.Equals(_selectedCategory, value, StringComparison.Ordinal))
            {
                _selectedCategory = value;
                OnPropertyChanged();
            }
        }
    }

    public string Description
    {
        get => _description;
        set
        {
            if (!string.Equals(_description, value, StringComparison.Ordinal))
            {
                _description = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
    }

    public bool AttachGameInfo
    {
        get => _attachGameInfo;
        set
        {
            if (_attachGameInfo != value)
            {
                _attachGameInfo = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowGamePicker));
            }
        }
    }

    public GameItemViewModel? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (!ReferenceEquals(_selectedGame, value))
            {
                _selectedGame = value;
                OnPropertyChanged();
            }
        }
    }

    public bool HasAvailableGames => AvailableGames.Count > 0;
    public bool ShowNoGamesHint => !HasAvailableGames;
    public bool ShowGamePicker => HasAvailableGames && AttachGameInfo;

    public bool CanSubmit =>
        !string.IsNullOrWhiteSpace(ReportTitle) &&
        !string.IsNullOrWhiteSpace(Description);

    public BugReportDraft? ResultDraft { get; private set; }

    private void OnSubmitClick(object sender, RoutedEventArgs e)
    {
        if (!CanSubmit)
        {
            return;
        }

        ResultDraft = new BugReportDraft(
            Title: ReportTitle.Trim(),
            Category: SelectedCategory,
            Description: Description.Trim(),
            AttachGameInfo: AttachGameInfo && SelectedGame is not null,
            SelectedGame: AttachGameInfo ? SelectedGame : null);

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
