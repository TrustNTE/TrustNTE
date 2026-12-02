using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using TrustNTE.Models.VersionActivity;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.VersionActivity;
using TrustNTE.ViewModels.Pages;
using TrustNTE.Services.SpearFish;




namespace TrustNTE.ViewModels.Pages
{
    /// <summary>左侧分类（与 XAML 里 RadioButton 的 CommandParameter 字符串一一对应）。</summary>
    public enum VersionActivityCategory
    {
        Favorites,
        Likes,
        Current,
        All,
        History,
    }

    /// <summary>
    /// 版本活动总页面 VM。
    /// 启动入口两处：列表行 QuickStart + 详情区按钮，均走 SpearFishRunner.Start/Stop。
    /// </summary>
    public partial class VersionActivityPageViewModel : ObservableObject, IDisposable
    {
        private const int SearchDebounceMilliseconds = 250;

        /// <summary>route → 详情 View 类型（由 DI 解析创建，支持带参注入）。新活动在此加一行。</summary>
        private static readonly Dictionary<string, Type> RouteViewTypes =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["FishingCatchBattle"] = typeof(TrustNTE.Views.Pages.VersionActivity.FishingCatchBattle.FishingCatchBattleView),
            };

        private readonly IVersionActivityCatalogService _catalogService;
        private readonly IVersionActivityStateService _stateService;
        private readonly ILogService _logService;
        private readonly IServiceProvider _serviceProvider;

        private readonly SpearFishRunner _spearFishRunner;
        private CancellationTokenSource? _searchCts;
        private bool _disposed;

        private readonly List<VersionActivityItemViewModel> _orderedItems = new();
        private readonly Dictionary<string, VersionActivityItemViewModel> _itemsById =
            new(StringComparer.OrdinalIgnoreCase);

        public ObservableCollection<VersionActivityItemViewModel> FilteredItems { get; } = new();

        [ObservableProperty]
        private VersionActivityCategory _selectedCategory = VersionActivityCategory.All;

        [ObservableProperty]
        private string _searchText = string.Empty;

        [ObservableProperty]
        private bool _isDetailOpen;

        [ObservableProperty]
        private VersionActivityItemViewModel? _selectedItem;

        [ObservableProperty]
        private object? _detailContent;

        public bool ShowList => !IsDetailOpen;
        public bool ShowNoFavorites { get; private set; }
        public bool ShowNoLikes { get; private set; }
        public bool ShowNoSearchResult { get; private set; }
        public bool ShowNoActivities { get; private set; }

        public bool ShowDetailHost => SelectedItem != null
            && SelectedItem.IsDetailEnabled
            && DetailContent != null;

        public bool ShowDetailPlaceholder => SelectedItem != null && !SelectedItem.IsDetailEnabled;

        public VersionActivityPageViewModel(
            IVersionActivityCatalogService catalogService,
            IVersionActivityStateService stateService,
            ILogService logService,
            IServiceProvider serviceProvider,
            SpearFishRunner spearFishRunner)
        {
            _catalogService = catalogService;
            _stateService = stateService;
            _logService = logService;
            _serviceProvider = serviceProvider;
            _spearFishRunner = spearFishRunner;
            _catalogService.CatalogChanged += OnCatalogChanged;
            _stateService.StateChanged += OnStateChanged; 
            RebuildItems();
        }

        private void OnCatalogChanged(object? sender, EventArgs e) => RebuildItems();

        private void OnStateChanged(object? sender, EventArgs e) => RefreshFiltered();


        private void RebuildItems()
        {
            foreach (var old in _itemsById.Values)
                old.Detach();

            _itemsById.Clear();
            _orderedItems.Clear();

            foreach (var info in _catalogService.Activities)
            {
                bool detailEnabled =
                    !string.IsNullOrWhiteSpace(info.Route)
                    && RouteViewTypes.ContainsKey(info.Route);

                var item = new VersionActivityItemViewModel(info, detailEnabled, _stateService, _logService);
                _itemsById[info.Id] = item;
                _orderedItems.Add(item);
            }

            CloseDetailCore();
            RefreshFiltered();
        }

        [RelayCommand]
        private void SelectCategory(string category)
        {
            if (Enum.TryParse(category, out VersionActivityCategory parsed))
                SelectedCategory = parsed;

            CloseDetailCore();
            RefreshFiltered();
        }

        partial void OnSearchTextChanged(string value)
        {
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            _ = DebounceRefreshAsync(_searchCts.Token);
        }

        private async Task DebounceRefreshAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(SearchDebounceMilliseconds, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            RefreshFiltered();
        }

        private void RefreshFiltered()
        {
            IEnumerable<VersionActivityItemViewModel> query = _orderedItems;

            query = SelectedCategory switch
            {
                VersionActivityCategory.Favorites => query.Where(i => i.IsFavorited),
                VersionActivityCategory.Likes => query.Where(i => i.IsLiked),
                VersionActivityCategory.Current => query.Where(i => i.StageKind == VersionStage.Current),
                VersionActivityCategory.History => query.Where(i => i.StageKind == VersionStage.History),
                _ => query,
            };

            string keyword = (SearchText ?? string.Empty).Trim();
            if (keyword.Length > 0)
            {
                query = query.Where(i =>
                    i.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Version.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Info.Tags.Any(t => t.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
            }

            FilteredItems.Clear();
            foreach (var item in query)
                FilteredItems.Add(item);

            ShowNoFavorites = SelectedCategory == VersionActivityCategory.Favorites
                && FilteredItems.Count == 0 && keyword.Length == 0;
            ShowNoLikes = SelectedCategory == VersionActivityCategory.Likes
                && FilteredItems.Count == 0 && keyword.Length == 0;
            ShowNoSearchResult = keyword.Length > 0 && FilteredItems.Count == 0;
            ShowNoActivities = keyword.Length == 0
                && FilteredItems.Count == 0
                && SelectedCategory is not (VersionActivityCategory.Favorites or VersionActivityCategory.Likes);

            OnPropertyChanged(nameof(ShowNoFavorites));
            OnPropertyChanged(nameof(ShowNoLikes));
            OnPropertyChanged(nameof(ShowNoSearchResult));
            OnPropertyChanged(nameof(ShowNoActivities));
        }

        [RelayCommand]
        private void OpenDetail(VersionActivityItemViewModel? item)
        {
            if (item is null)
                return;

            SelectedItem = item;

            DetailContent = item.IsDetailEnabled
                ? _serviceProvider.GetRequiredService(RouteViewTypes[item.Info.Route])
                : null;

            IsDetailOpen = true;
            RefreshDetailVisibility();
        }

        /// <summary>快速启动：捕鱼 = 启停切换；其余活动提示走详情页。</summary>
        [RelayCommand]
        private void QuickStart(string? activityId)
        {

            if (string.Equals(activityId, "fishing-catch-battle", StringComparison.OrdinalIgnoreCase))
            {
                if (_spearFishRunner.IsRunning)
                {
                    _spearFishRunner.Stop();    // 在跑 → 停
                }
                else
                {
                    _spearFishRunner.Start();   // 没跑 → 启
                }
                return;
            }

            _logService.Log("[版本活动] 该活动暂未接入快速启动，可从详情页操作");
        }

        [RelayCommand]
        private void CloseDetail() => CloseDetailCore();


        private void CloseDetailCore()
        {
            IsDetailOpen = false;
            SelectedItem = null;
            DetailContent = null;
            RefreshDetailVisibility();
        }

        private void RefreshDetailVisibility()
        {
            OnPropertyChanged(nameof(ShowList));
            OnPropertyChanged(nameof(ShowDetailHost));
            OnPropertyChanged(nameof(ShowDetailPlaceholder));
        }

        /// <summary>Transient 生命周期下防事件挂留；Singleton 下调用亦无害。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _catalogService.CatalogChanged -= OnCatalogChanged;
            _stateService.StateChanged -= OnStateChanged;
        }
    }
}
