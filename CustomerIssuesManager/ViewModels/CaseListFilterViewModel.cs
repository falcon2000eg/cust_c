using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.ViewModels;

public enum QuickFilterChipMode
{
    All,
    Active,
    Urgent,
    CurrentMonth
}

public sealed record QuickFilterChipCounts(
    int TotalCount,
    int ActiveCount,
    int UrgentCount,
    int CurrentMonthCount);

public sealed record CaseEmptyStateInfo(
    bool IsVisible,
    string Title,
    string Hint);

public sealed record CaseLookupSnapshot(
    IReadOnlyList<IssueCategory> AllCategories,
    IReadOnlyList<IssueCategory> ActiveCategories,
    IReadOnlyList<string> CategoryFilterOptions);

public sealed record EmployeeLookupSnapshot(
    IReadOnlyList<Employee> AllEmployees,
    IReadOnlyList<Employee> ActiveEmployees);

/// <summary>
/// Unit-testable ViewModel owning MainWindow's case list, quick search, collapsible advanced filters,
/// quick filter chips, sorting, monthly grouping state, empty-state messaging, and lookup loading.
/// </summary>
public sealed class CaseListFilterViewModel : ViewModelBase
{
    public const string DefaultSortOption = "تاريخ الإنشاء (الأحدث)";

    private static readonly IReadOnlyList<string> DefaultSortOptions = new[]
    {
        "تاريخ الإنشاء (الأحدث)",
        "تاريخ الإنشاء (الأقدم)",
        "رقم الشكوى",
        "اسم العميل",
        "رقم المشترك",
        "حالة الشكوى",
        "الأولوية",
        "الموظف المسؤول",
        "التصنيف"
    };

    private static readonly IReadOnlyList<string> DefaultSearchTypeOptions = new[]
    {
        "الكل",
        "رقم الشكوى",
        "اسم العميل",
        "موضوع الشكوى",
        "رقم المشترك",
        CaseFilterHelper.PhoneSearchType,
        "التصنيف",
        "حالة الشكوى",
        "الأولوية",
        "الموظف المسؤول"
    };

    private readonly ICaseService _caseService;
    private readonly ICorrespondenceService _correspondenceService;
    private readonly IEmployeeService _employeeService;
    private readonly TimeProvider _timeProvider;

    private List<Case> _allCases = new();
    private List<Case>? _advancedSearchResults;
    private List<CaseListItem> _allCaseItems = new();
    private List<CaseListItem>? _advancedSearchCaseItems;
    private QuickFilterChipCounts? _cachedSqlChipCounts;
    private List<IssueCategory> _allCategories = new();
    private List<IssueCategory> _activeCategories = new();
    private List<Employee> _allEmployees = new();
    private List<Employee> _activeEmployees = new();

    private QuickFilterChipMode _activeQuickFilterChip = QuickFilterChipMode.All;
    private string _searchText = string.Empty;
    private string _searchType = CaseFilterHelper.AllSentinel;
    private bool _includeFullText;
    private string _statusFilter = CaseFilterHelper.AllSentinel;
    private string _categoryFilter = CaseFilterHelper.AllSentinel;
    private string _priorityFilter = CaseFilterHelper.AllSentinel;
    private string _responsibleEmployeeFilter = CaseFilterHelper.AllSentinel;
    private string _yearFilter = CaseFilterHelper.AllSentinel;
    private string _monthFilter = CaseFilterHelper.AllSentinel;
    private string _agingFilter = CaseFilterHelper.AllSentinel;
    private string _sortBy = DefaultSortOption;
    private bool _isMonthlyGroupingEnabled = true;

    public CaseListFilterViewModel(
        ICaseService caseService,
        ICorrespondenceService correspondenceService,
        IEmployeeService employeeService,
        TimeProvider timeProvider)
    {
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _correspondenceService = correspondenceService ?? throw new ArgumentNullException(nameof(correspondenceService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public static IReadOnlyList<string> SortOptions => DefaultSortOptions;
    public static IReadOnlyList<string> SearchTypeOptions => DefaultSearchTypeOptions;

    public List<Case> AllCases
    {
        get => _allCases;
        set
        {
            _allCases = value ?? new List<Case>();
            OnPropertyChanged();
        }
    }

    public List<Case>? AdvancedSearchResults
    {
        get => _advancedSearchResults;
        set
        {
            _advancedSearchResults = value;
            _advancedSearchCaseItems = value?.Select(c => CaseListItem.FromCase(c)).ToList();
            OnPropertyChanged();
            OnPropertyChanged(nameof(AdvancedSearchCaseItems));
        }
    }

    public List<CaseListItem> AllCaseItems
    {
        get => _allCaseItems;
        set
        {
            _allCaseItems = value ?? new List<CaseListItem>();
            OnPropertyChanged();
        }
    }

    public List<CaseListItem>? AdvancedSearchCaseItems
    {
        get => _advancedSearchCaseItems;
        set
        {
            _advancedSearchCaseItems = value;
            OnPropertyChanged();
        }
    }

    public List<IssueCategory> AllCategories => _allCategories;
    public List<IssueCategory> ActiveCategories => _activeCategories;
    public List<Employee> AllEmployees => _allEmployees;
    public List<Employee> ActiveEmployees => _activeEmployees;

    public QuickFilterChipMode ActiveQuickFilterChip
    {
        get => _activeQuickFilterChip;
        set => SetProperty(ref _activeQuickFilterChip, value);
    }

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value ?? string.Empty);
    }

    public string SearchType
    {
        get => _searchType;
        set => SetProperty(ref _searchType, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public bool IncludeFullText
    {
        get => _includeFullText;
        set => SetProperty(ref _includeFullText, value);
    }

    public string StatusFilter
    {
        get => _statusFilter;
        set => SetProperty(ref _statusFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string CategoryFilter
    {
        get => _categoryFilter;
        set => SetProperty(ref _categoryFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string PriorityFilter
    {
        get => _priorityFilter;
        set => SetProperty(ref _priorityFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string ResponsibleEmployeeFilter
    {
        get => _responsibleEmployeeFilter;
        set => SetProperty(ref _responsibleEmployeeFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string YearFilter
    {
        get => _yearFilter;
        set => SetProperty(ref _yearFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string MonthFilter
    {
        get => _monthFilter;
        set => SetProperty(ref _monthFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string AgingFilter
    {
        get => _agingFilter;
        set => SetProperty(ref _agingFilter, string.IsNullOrWhiteSpace(value) ? CaseFilterHelper.AllSentinel : value);
    }

    public string SortBy
    {
        get => _sortBy;
        set => SetProperty(ref _sortBy, string.IsNullOrWhiteSpace(value) ? DefaultSortOption : value);
    }

    public bool IsMonthlyGroupingEnabled
    {
        get => _isMonthlyGroupingEnabled;
        set => SetProperty(ref _isMonthlyGroupingEnabled, value);
    }

    public void ResetForDatabaseRestore()
    {
        _allCases = new List<Case>();
        _advancedSearchResults = null;
        _allCaseItems = new List<CaseListItem>();
        _advancedSearchCaseItems = null;
        _cachedSqlChipCounts = null;
        _activeQuickFilterChip = QuickFilterChipMode.All;
        _searchText = string.Empty;
        OnPropertyChanged(nameof(AllCases));
        OnPropertyChanged(nameof(AdvancedSearchResults));
        OnPropertyChanged(nameof(AllCaseItems));
        OnPropertyChanged(nameof(AdvancedSearchCaseItems));
        OnPropertyChanged(nameof(ActiveQuickFilterChip));
        OnPropertyChanged(nameof(SearchText));
    }

    public async Task<CaseLookupSnapshot> LoadCategoriesAsync()
    {
        _allCategories = (await _caseService.GetAllCategoriesAsync()).ToList();
        _activeCategories = _allCategories.Where(c => c.IsActive).ToList();
        var filterCategories = CategoryPickerOption.BuildFilterOptions(_allCategories);
        return new CaseLookupSnapshot(_allCategories, _activeCategories, filterCategories);
    }

    public async Task<IReadOnlyList<string>> LoadStatusOptionsAsync()
    {
        var statusOptions = await _caseService.GetAvailableStatusesAsync();
        var statusList = statusOptions?.ToList() ?? new List<string>();
        var basicStatuses = new[] { CaseStatuses.New, CaseStatuses.InProgress, CaseStatuses.Solved, CaseStatuses.Closed };
        foreach (var status in basicStatuses)
        {
            if (!statusList.Contains(status))
            {
                statusList.Add(status);
            }
        }

        return statusList;
    }

    public async Task<IReadOnlyList<string>> LoadYearsAsync()
    {
        return (await _caseService.GetAvailableYearsAsync()).ToList();
    }

    public async Task<EmployeeLookupSnapshot> LoadEmployeesAsync()
    {
        var employees = (await _employeeService.GetAllEmployeesAsync()).ToList();
        var activeEmployees = (await _employeeService.GetActiveEmployeesAsync()).ToList();
        _allEmployees = employees;
        _activeEmployees = activeEmployees;
        return new EmployeeLookupSnapshot(_allEmployees, _activeEmployees);
    }

    public async Task<List<Case>> LoadAllCasesAsync()
    {
        var cases = (await _caseService.GetAllCasesAsync()).ToList();
        _allCases = cases;
        OnPropertyChanged(nameof(AllCases));
        return _allCases;
    }

    public async Task<List<CaseListItem>> LoadCaseListItemsAsync()
    {
        var items = await _caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
        _allCaseItems = items;
        OnPropertyChanged(nameof(AllCaseItems));
        return _allCaseItems;
    }

    public async Task<QuickFilterChipCounts> LoadQuickFilterChipCountsAsync()
    {
        var sqlCounts = await _caseService.GetQuickFilterChipCountsAsync();
        var mapped = new QuickFilterChipCounts(
            sqlCounts.TotalCount,
            sqlCounts.ActiveCount,
            sqlCounts.UrgentCount,
            sqlCounts.CurrentMonthCount);
        _cachedSqlChipCounts = mapped;
        return mapped;
    }

    public void RefreshCaseItemsAfterReload(List<CaseListItem> freshItems, int? selectCaseId, bool clearAdvancedSearch)
    {
        _allCaseItems = IsMonthlyGroupingEnabled
            ? SortCaseListItemsForMonthlyGrouping(freshItems, SortBy)
            : SortCaseListItems(freshItems, SortBy);

        if (clearAdvancedSearch)
        {
            _advancedSearchResults = null;
            _advancedSearchCaseItems = null;
        }
        else if (_advancedSearchCaseItems != null)
        {
            var freshById = _allCaseItems.ToDictionary(c => c.Id);
            var refreshedResults = new List<CaseListItem>(_advancedSearchCaseItems.Count + 1);
            var seenIds = new HashSet<int>();

            foreach (var oldItem in _advancedSearchCaseItems)
            {
                if (freshById.TryGetValue(oldItem.Id, out var updated) && seenIds.Add(updated.Id))
                {
                    refreshedResults.Add(updated);
                }
            }

            if (selectCaseId.HasValue &&
                freshById.TryGetValue(selectCaseId.Value, out var newlyCreated) &&
                seenIds.Add(newlyCreated.Id))
            {
                refreshedResults.Insert(0, newlyCreated);
            }

            _advancedSearchCaseItems = IsMonthlyGroupingEnabled
                ? SortCaseListItemsForMonthlyGrouping(refreshedResults, SortBy)
                : SortCaseListItems(refreshedResults, SortBy);
        }

        OnPropertyChanged(nameof(AllCaseItems));
        OnPropertyChanged(nameof(AdvancedSearchCaseItems));
    }

    public IReadOnlyList<string> BuildResponsibleEmployeeFilterOptionsFromItems()
    {
        return EmployeePickerOption.BuildFilterOptions(_activeEmployees, _allCaseItems);
    }

    public void ReplaceOrInsertCaseItem(Case updatedCase, bool resortLists = false)
    {
        ArgumentNullException.ThrowIfNull(updatedCase);
        var updatedItem = CaseListItem.FromCase(updatedCase);
        ReplaceOrInsertCaseItemInList(_allCaseItems, updatedItem);
        if (resortLists)
        {
            _allCaseItems = IsMonthlyGroupingEnabled
                ? SortCaseListItemsForMonthlyGrouping(_allCaseItems, SortBy)
                : SortCaseListItems(_allCaseItems, SortBy);
        }

        if (_advancedSearchCaseItems != null)
        {
            var advIdx = _advancedSearchCaseItems.FindIndex(c => c.Id == updatedItem.Id);
            if (advIdx >= 0)
            {
                _advancedSearchCaseItems[advIdx] = updatedItem;
                if (resortLists)
                {
                    _advancedSearchCaseItems = IsMonthlyGroupingEnabled
                        ? SortCaseListItemsForMonthlyGrouping(_advancedSearchCaseItems, SortBy)
                        : SortCaseListItems(_advancedSearchCaseItems, SortBy);
                }
            }
        }
    }

    public static void ReplaceOrInsertCaseItemInList(List<CaseListItem> list, CaseListItem updatedItem)
    {
        var idx = list.FindIndex(c => c.Id == updatedItem.Id);
        if (idx >= 0)
        {
            list[idx] = updatedItem;
        }
        else
        {
            list.Insert(0, updatedItem);
        }
    }

    public async Task<List<Correspondence>> SearchCorrespondencesByYearlyNumberAsync(string yearlyNumber)
    {
        return (await _correspondenceService.SearchCorrespondencesByYearlyNumberAsync(yearlyNumber)).ToList();
    }

    public void RefreshCasesAfterReload(List<Case> freshCases, int? selectCaseId, bool clearAdvancedSearch)
    {
        _allCases = SortCaseList(freshCases, SortBy);

        if (clearAdvancedSearch)
        {
            _advancedSearchResults = null;
        }
        else if (_advancedSearchResults != null)
        {
            var freshById = _allCases.ToDictionary(c => c.Id);
            var refreshedResults = new List<Case>(_advancedSearchResults.Count + 1);
            var seenIds = new HashSet<int>();

            foreach (var oldItem in _advancedSearchResults)
            {
                if (freshById.TryGetValue(oldItem.Id, out var updated) && seenIds.Add(updated.Id))
                {
                    refreshedResults.Add(updated);
                }
            }

            // Include newly created case when viewing advanced search results so auto-open works smoothly
            if (selectCaseId.HasValue &&
                freshById.TryGetValue(selectCaseId.Value, out var newlyCreated) &&
                seenIds.Add(newlyCreated.Id))
            {
                refreshedResults.Insert(0, newlyCreated);
            }

            _advancedSearchResults = SortCaseList(refreshedResults, SortBy);
        }

        OnPropertyChanged(nameof(AllCases));
        OnPropertyChanged(nameof(AdvancedSearchResults));
    }

    public IReadOnlyList<string> BuildResponsibleEmployeeFilterOptions()
    {
        return EmployeePickerOption.BuildFilterOptions(_activeEmployees, _allCases);
    }

    public void ReplaceOrInsertCase(Case updatedCase, bool resortLists = false)
    {
        ArgumentNullException.ThrowIfNull(updatedCase);

        ReplaceOrInsertCaseInList(_allCases, updatedCase);
        if (resortLists)
        {
            _allCases = SortCaseList(_allCases, SortBy);
        }

        if (_advancedSearchResults != null)
        {
            var advIdx = _advancedSearchResults.FindIndex(c => c.Id == updatedCase.Id);
            if (advIdx >= 0)
            {
                _advancedSearchResults[advIdx] = updatedCase;
                if (resortLists)
                {
                    _advancedSearchResults = SortCaseList(_advancedSearchResults, SortBy);
                }
            }
        }
    }

    public static void ReplaceOrInsertCaseInList(List<Case> list, Case updatedCase)
    {
        var idx = list.FindIndex(c => c.Id == updatedCase.Id);
        if (idx >= 0)
        {
            list[idx] = updatedCase;
        }
        else
        {
            list.Insert(0, updatedCase);
        }
    }

    public void ApplyCurrentSort()
    {
        if (_advancedSearchResults != null)
        {
            _advancedSearchResults = SortCaseList(_advancedSearchResults, SortBy);
        }
        else
        {
            _allCases = SortCaseList(_allCases, SortBy);
        }

        if (_advancedSearchCaseItems != null)
        {
            _advancedSearchCaseItems = IsMonthlyGroupingEnabled
                ? SortCaseListItemsForMonthlyGrouping(_advancedSearchCaseItems, SortBy)
                : SortCaseListItems(_advancedSearchCaseItems, SortBy);
        }
        else if (_allCaseItems.Count > 0)
        {
            _allCaseItems = IsMonthlyGroupingEnabled
                ? SortCaseListItemsForMonthlyGrouping(_allCaseItems, SortBy)
                : SortCaseListItems(_allCaseItems, SortBy);
        }
    }

    public QuickFilterChipCounts ComputeQuickFilterChipCounts()
    {
        if (_allCases.Count == 0 && _allCaseItems.Count > 0)
        {
            return ComputeQuickFilterChipCountsFromItems();
        }

        if (_allCases.Count == 0 && _cachedSqlChipCounts != null)
        {
            return _cachedSqlChipCounts;
        }

        var now = _timeProvider.GetLocalNow().DateTime;
        int totalCount = _allCases.Count;
        int activeCount = 0;
        int urgentCount = 0;
        int currentMonthCount = 0;
        for (int i = 0; i < totalCount; i++)
        {
            var c = _allCases[i];
            if (CaseStatuses.IsActive(c.Status)) activeCount++;
            if (string.Equals(CasePriorities.Normalize(c.Priority), CasePriorities.Urgent, StringComparison.Ordinal)) urgentCount++;
            var effectiveDate = c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year > 1900
                ? c.ReceivedDate
                : c.CreatedDate;
            if (effectiveDate.HasValue && effectiveDate.Value.Year == now.Year && effectiveDate.Value.Month == now.Month) currentMonthCount++;
        }

        return new QuickFilterChipCounts(totalCount, activeCount, urgentCount, currentMonthCount);
    }

    public QuickFilterChipCounts ComputeQuickFilterChipCountsFromItems()
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        int totalCount = _allCaseItems.Count;
        int activeCount = 0;
        int urgentCount = 0;
        int currentMonthCount = 0;
        for (int i = 0; i < totalCount; i++)
        {
            var c = _allCaseItems[i];
            if (CaseStatuses.IsActive(c.Status)) activeCount++;
            if (string.Equals(CasePriorities.Normalize(c.Priority), CasePriorities.Urgent, StringComparison.Ordinal)) urgentCount++;
            var effectiveDate = c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year > 1900
                ? c.ReceivedDate
                : c.CreatedDate;
            if (effectiveDate.HasValue && effectiveDate.Value.Year == now.Year && effectiveDate.Value.Month == now.Month) currentMonthCount++;
        }

        return new QuickFilterChipCounts(totalCount, activeCount, urgentCount, currentMonthCount);
    }

    public QuickFilterChipMode ApplyQuickFilterChip(QuickFilterChipMode targetMode)
    {
        var nextMode = targetMode == QuickFilterChipMode.All
            ? QuickFilterChipMode.All
            : (_activeQuickFilterChip == targetMode ? QuickFilterChipMode.All : targetMode);

        var previousMode = _activeQuickFilterChip;
        _advancedSearchResults = null;
        _advancedSearchCaseItems = null;
        _activeQuickFilterChip = nextMode;

        if (nextMode == QuickFilterChipMode.All)
        {
            StatusFilter = CaseFilterHelper.AllSentinel;
            PriorityFilter = CaseFilterHelper.AllSentinel;
            YearFilter = CaseFilterHelper.AllSentinel;
            MonthFilter = CaseFilterHelper.AllSentinel;
        }
        else if (nextMode == QuickFilterChipMode.Active)
        {
            StatusFilter = CaseFilterHelper.AllSentinel;
            if (previousMode == QuickFilterChipMode.Urgent)
            {
                PriorityFilter = CaseFilterHelper.AllSentinel;
            }
            if (previousMode == QuickFilterChipMode.CurrentMonth)
            {
                YearFilter = CaseFilterHelper.AllSentinel;
                MonthFilter = CaseFilterHelper.AllSentinel;
            }
        }
        else if (nextMode == QuickFilterChipMode.Urgent)
        {
            PriorityFilter = CasePriorities.Urgent;
            if (previousMode == QuickFilterChipMode.CurrentMonth)
            {
                YearFilter = CaseFilterHelper.AllSentinel;
                MonthFilter = CaseFilterHelper.AllSentinel;
            }
        }
        else if (nextMode == QuickFilterChipMode.CurrentMonth)
        {
            var now = _timeProvider.GetLocalNow().DateTime;
            YearFilter = now.Year.ToString(CultureInfo.InvariantCulture);
            MonthFilter = CaseNumberHelper.FormatMonthFilterOption(now.Month);
            if (previousMode == QuickFilterChipMode.Urgent)
            {
                PriorityFilter = CaseFilterHelper.AllSentinel;
            }
        }

        OnPropertyChanged(nameof(ActiveQuickFilterChip));
        return nextMode;
    }

    public QuickFilterChipMode SyncQuickFilterChipFromDropdowns()
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        var currentYearStr = now.Year.ToString(CultureInfo.InvariantCulture);
        var currentMonthStr = CaseNumberHelper.FormatMonthFilterOption(now.Month);

        if (_activeQuickFilterChip == QuickFilterChipMode.Active && IsSpecificDropdownFilter(StatusFilter))
        {
            _activeQuickFilterChip = QuickFilterChipMode.All;
        }
        else if (_activeQuickFilterChip == QuickFilterChipMode.Urgent &&
                 !string.Equals(PriorityFilter, CasePriorities.Urgent, StringComparison.Ordinal))
        {
            _activeQuickFilterChip = QuickFilterChipMode.All;
        }
        else if (_activeQuickFilterChip == QuickFilterChipMode.CurrentMonth &&
                 (!string.Equals(YearFilter, currentYearStr, StringComparison.Ordinal) ||
                  !string.Equals(MonthFilter, currentMonthStr, StringComparison.Ordinal)))
        {
            _activeQuickFilterChip = QuickFilterChipMode.All;
        }

        if (_activeQuickFilterChip == QuickFilterChipMode.All)
        {
            if (string.Equals(PriorityFilter, CasePriorities.Urgent, StringComparison.Ordinal) &&
                !IsSpecificDropdownFilter(StatusFilter) &&
                !IsSpecificDropdownFilter(YearFilter) &&
                !IsSpecificDropdownFilter(MonthFilter))
            {
                _activeQuickFilterChip = QuickFilterChipMode.Urgent;
            }
            else if (string.Equals(YearFilter, currentYearStr, StringComparison.Ordinal) &&
                     string.Equals(MonthFilter, currentMonthStr, StringComparison.Ordinal) &&
                     !IsSpecificDropdownFilter(StatusFilter) &&
                     !IsSpecificDropdownFilter(PriorityFilter))
            {
                _activeQuickFilterChip = QuickFilterChipMode.CurrentMonth;
            }
        }

        OnPropertyChanged(nameof(ActiveQuickFilterChip));
        return _activeQuickFilterChip;
    }

    public void ApplyInitialFilter(MainWindowInitialFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        _advancedSearchResults = null;
        _advancedSearchCaseItems = null;
        _activeQuickFilterChip = filter.ActiveOnly
            ? QuickFilterChipMode.Active
            : QuickFilterChipMode.All;

        if (!string.IsNullOrWhiteSpace(filter.StatusFilter))
        {
            StatusFilter = filter.StatusFilter.Trim();
        }

        if (filter.YearFilter.HasValue)
        {
            YearFilter = filter.YearFilter.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (filter.MonthFilter.HasValue)
        {
            var monthLabel = CaseNumberHelper.GetMonthFilterOptions()
                .FirstOrDefault(m => CaseNumberHelper.TryParseMonthFilter(m, out int parsed) && parsed == filter.MonthFilter.Value);
            if (!string.IsNullOrWhiteSpace(monthLabel))
            {
                MonthFilter = monthLabel;
            }
        }

        if (!string.IsNullOrWhiteSpace(filter.AgingBucketFilter))
        {
            AgingFilter = filter.AgingBucketFilter.Trim();
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchType))
        {
            SearchType = filter.SearchType.Trim();
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            SearchText = filter.SearchText;
        }

        SyncQuickFilterChipFromDropdowns();
    }

    public void ClearAllFilters()
    {
        SearchText = string.Empty;
        IncludeFullText = false;
        StatusFilter = CaseFilterHelper.AllSentinel;
        CategoryFilter = CaseFilterHelper.AllSentinel;
        PriorityFilter = CaseFilterHelper.AllSentinel;
        YearFilter = CaseFilterHelper.AllSentinel;
        MonthFilter = CaseFilterHelper.AllSentinel;
        AgingFilter = CaseFilterHelper.AllSentinel;
        SearchType = CaseFilterHelper.AllSentinel;
        ResponsibleEmployeeFilter = CaseFilterHelper.AllSentinel;
        ActiveQuickFilterChip = QuickFilterChipMode.All;
        AdvancedSearchResults = null;
        AdvancedSearchCaseItems = null;
    }

    public string GetQuickSearchPlaceholder()
    {
        return SearchType switch
        {
            "رقم الشكوى" => "ابحث برقم الشكوى (مثال: 2026-01-0001)...",
            "اسم العميل" => "ابحث باسم العميل...",
            "موضوع الشكوى" or "عنوان القضية" => "ابحث في موضوع الشكوى...",
            "رقم المشترك" => "ابحث برقم المشترك (بشرطات أو بدون)...",
            CaseFilterHelper.PhoneSearchType => "ابحث برقم الهاتف...",
            "التصنيف" => "ابحث باسم التصنيف...",
            "حالة الشكوى" or "حالة المشكلة" => "ابحث بحالة الشكوى (جديدة، قيد التنفيذ...)...",
            "الأولوية" => "ابحث بالأولوية (عاجلة، عالية، عادية، منخفضة)...",
            "الموظف المسؤول" => "ابحث باسم الموظف المسؤول...",
            _ when IncludeFullText => "ابحث أيضاً في وصف الشكوى والإجراءات وعنوان السكن...",
            _ => "ابحث برقم الشكوى أو اسم العميل أو الموضوع أو رقم المشترك أو الهاتف..."
        };
    }

    public static bool IsSpecificDropdownFilter(string? value)
    {
        var trimmed = value?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               !string.Equals(trimmed, CaseFilterHelper.AllSentinel, StringComparison.Ordinal);
    }

    public int GetActiveAdvancedFilterCount()
    {
        int count = 0;
        if (IsSpecificDropdownFilter(StatusFilter)) count++;
        if (IsSpecificDropdownFilter(CategoryFilter)) count++;
        if (IsSpecificDropdownFilter(PriorityFilter)) count++;
        if (IsSpecificDropdownFilter(YearFilter)) count++;
        if (IsSpecificDropdownFilter(MonthFilter)) count++;
        if (CaseAgingHelper.IsSpecificAgingFilter(AgingFilter)) count++;
        if (IsSpecificDropdownFilter(ResponsibleEmployeeFilter)) count++;
        return count;
    }

    public string GetAdvancedFiltersHeader()
    {
        int activeCount = GetActiveAdvancedFilterCount();
        return activeCount > 0
            ? $"فلاتر متقدمة (نشط: {activeCount})"
            : "فلاتر متقدمة";
    }

    public bool HasAnyActiveFilter()
    {
        return _advancedSearchResults != null ||
               _advancedSearchCaseItems != null ||
               _activeQuickFilterChip != QuickFilterChipMode.All ||
               IncludeFullText ||
               CaseFilterHelper.HasActiveFilter(
                   SearchText?.Trim(),
                   YearFilter,
                   StatusFilter,
                   CategoryFilter,
                   PriorityFilter,
                   ResponsibleEmployeeFilter,
                   MonthFilter,
                   AgingFilter);
    }

    public bool HasCollectionFilterPredicate()
    {
        bool hasBaseFilter = CaseFilterHelper.HasActiveFilter(
            SearchText?.Trim(),
            YearFilter,
            StatusFilter,
            CategoryFilter,
            PriorityFilter,
            ResponsibleEmployeeFilter,
            MonthFilter,
            AgingFilter);
        return hasBaseFilter || _activeQuickFilterChip != QuickFilterChipMode.All;
    }

    public bool MatchesCurrentFilters(Case caseItem)
    {
        ArgumentNullException.ThrowIfNull(caseItem);
        var currentDate = _timeProvider.GetLocalNow().DateTime;
        var compiled = BuildCompiledSearchContext(currentDate.Date);
        return MatchesCurrentFiltersCompiled(caseItem, compiled, currentDate);
    }

    public CaseFilterHelper.CompiledSearchContext BuildCompiledSearchContext(DateTime? today = null)
    {
        return CaseFilterHelper.CompileFilter(
            SearchText?.Trim() ?? string.Empty,
            SearchType,
            YearFilter,
            StatusFilter,
            CategoryFilter,
            PriorityFilter,
            ResponsibleEmployeeFilter,
            MonthFilter,
            AgingFilter,
            IncludeFullText,
            today ?? _timeProvider.GetLocalNow().DateTime.Date);
    }

    public Predicate<object> BuildCompiledCollectionFilterPredicate()
    {
        var currentDate = _timeProvider.GetLocalNow().DateTime;
        var compiled = BuildCompiledSearchContext(currentDate.Date);
        var activeChip = _activeQuickFilterChip;

        return item => item switch
        {
            CaseListItem listItem => MatchesCurrentFiltersCompiled(listItem, compiled, currentDate, activeChip),
            Case caseItem => MatchesCurrentFiltersCompiled(caseItem, compiled, currentDate, activeChip),
            _ => false
        };
    }

    private bool MatchesCurrentFiltersCompiled(
        Case caseItem,
        CaseFilterHelper.CompiledSearchContext compiled,
        DateTime currentDate,
        QuickFilterChipMode? chipOverride = null)
    {
        var chip = chipOverride ?? _activeQuickFilterChip;
        if (chip == QuickFilterChipMode.Active && CaseStatuses.IsTerminal(caseItem.Status))
        {
            return false;
        }

        if (chip == QuickFilterChipMode.Urgent &&
            !string.Equals(CasePriorities.Normalize(caseItem.Priority), CasePriorities.Urgent, StringComparison.Ordinal))
        {
            return false;
        }

        if (chip == QuickFilterChipMode.CurrentMonth)
        {
            var eff = CaseAgingHelper.GetEffectiveCaseDate(caseItem);
            if (!eff.HasValue || eff.Value.Year != currentDate.Year || eff.Value.Month != currentDate.Month)
            {
                return false;
            }
        }

        return CaseFilterHelper.MatchesCompiledFilter(caseItem, compiled);
    }

    private bool MatchesCurrentFiltersCompiled(
        CaseListItem item,
        CaseFilterHelper.CompiledSearchContext compiled,
        DateTime currentDate,
        QuickFilterChipMode? chipOverride = null)
    {
        var chip = chipOverride ?? _activeQuickFilterChip;
        if (chip == QuickFilterChipMode.Active && CaseStatuses.IsTerminal(item.Status))
        {
            return false;
        }

        if (chip == QuickFilterChipMode.Urgent &&
            !string.Equals(CasePriorities.Normalize(item.Priority), CasePriorities.Urgent, StringComparison.Ordinal))
        {
            return false;
        }

        if (chip == QuickFilterChipMode.CurrentMonth)
        {
            var eff = CaseAgingHelper.GetEffectiveCaseDate(item.ReceivedDate, item.CreatedDate);
            if (!eff.HasValue || eff.Value.Year != currentDate.Year || eff.Value.Month != currentDate.Month)
            {
                return false;
            }
        }

        return CaseFilterHelper.MatchesCompiledFilter(item, compiled);
    }

    public List<Case> GetOrderedSourceCases()
    {
        var sourceList = _advancedSearchResults ?? _allCases;
        return IsMonthlyGroupingEnabled
            ? SortCaseListForMonthlyGrouping(sourceList, SortBy)
            : sourceList.ToList();
    }

    public List<CaseListItem> GetOrderedSourceCaseItems()
    {
        var sourceList = _advancedSearchCaseItems ?? _allCaseItems;
        return IsMonthlyGroupingEnabled
            ? SortCaseListItemsForMonthlyGrouping(sourceList, SortBy)
            : SortCaseListItems(sourceList, SortBy);
    }

    public List<Case> GetFilteredAndOrderedCases()
    {
        var sourceList = _advancedSearchResults ?? _allCases;
        if (_advancedSearchResults != null || !HasCollectionFilterPredicate())
        {
            return IsMonthlyGroupingEnabled
                ? SortCaseListForMonthlyGrouping(sourceList, SortBy)
                : sourceList.ToList();
        }

        // Filter FIRST with a single pre-compiled context, then sort only the matched subset!
        var currentDate = _timeProvider.GetLocalNow().DateTime;
        var compiled = BuildCompiledSearchContext(currentDate.Date);
        var filtered = new List<Case>();
        for (int i = 0; i < sourceList.Count; i++)
        {
            var item = sourceList[i];
            if (MatchesCurrentFiltersCompiled(item, compiled, currentDate))
            {
                filtered.Add(item);
            }
        }

        return IsMonthlyGroupingEnabled
            ? SortCaseListForMonthlyGrouping(filtered, SortBy)
            : SortCaseList(filtered, SortBy);
    }

    public List<CaseListItem> GetFilteredAndOrderedCaseItems()
    {
        var sourceList = _advancedSearchCaseItems ?? _allCaseItems;
        if (_advancedSearchCaseItems != null || !HasCollectionFilterPredicate())
        {
            return IsMonthlyGroupingEnabled
                ? SortCaseListItemsForMonthlyGrouping(sourceList, SortBy)
                : SortCaseListItems(sourceList, SortBy);
        }

        var currentDate = _timeProvider.GetLocalNow().DateTime;
        var compiled = BuildCompiledSearchContext(currentDate.Date);
        var filtered = new List<CaseListItem>();
        for (int i = 0; i < sourceList.Count; i++)
        {
            var item = sourceList[i];
            if (MatchesCurrentFiltersCompiled(item, compiled, currentDate))
            {
                filtered.Add(item);
            }
        }

        return IsMonthlyGroupingEnabled
            ? SortCaseListItemsForMonthlyGrouping(filtered, SortBy)
            : SortCaseListItems(filtered, SortBy);
    }

    public CaseEmptyStateInfo BuildEmptyState(int displayedCount)
    {
        if (displayedCount > 0)
        {
            return new CaseEmptyStateInfo(false, string.Empty, string.Empty);
        }

        if (_allCases.Count == 0 && _allCaseItems.Count == 0 && _advancedSearchResults == null && _advancedSearchCaseItems == null)
        {
            return new CaseEmptyStateInfo(
                true,
                "لا توجد شكاوى مسجلة حالياً",
                "اضغط على «إضافة شكوى جديدة» لتسجيل أول شكوى في النظام.");
        }

        return new CaseEmptyStateInfo(
            true,
            "لا توجد شكاوى مطابقة للبحث أو الفلاتر الحالية",
            "جرّب تعديل كلمات البحث أو تغيير خيارات الفلترة.");
    }

    public string BuildSearchResultsSummary(int displayedCount)
    {
        return (_advancedSearchResults != null || _advancedSearchCaseItems != null)
            ? $"نتائج البحث المتقدم: {displayedCount} شكوى"
            : $"تم العثور على {displayedCount} نتيجة";
    }

    public string BuildActiveFilterSummaryForPdf()
    {
        if (_advancedSearchResults != null || _advancedSearchCaseItems != null)
        {
            return "نتائج البحث المتقدم";
        }

        var parts = new List<string>();

        var trimmedSearch = SearchText?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedSearch))
        {
            parts.Add($"بحث: \"{trimmedSearch}\"");
        }

        if (IsSpecificDropdownFilter(StatusFilter))
        {
            parts.Add($"الحالة: {StatusFilter}");
        }

        if (IsSpecificDropdownFilter(CategoryFilter))
        {
            parts.Add($"التصنيف: {CategoryFilter}");
        }

        if (IsSpecificDropdownFilter(PriorityFilter))
        {
            parts.Add($"الأولوية: {PriorityFilter}");
        }

        if (IsSpecificDropdownFilter(ResponsibleEmployeeFilter))
        {
            parts.Add($"الموظف المسؤول: {ResponsibleEmployeeFilter}");
        }

        if (IsSpecificDropdownFilter(YearFilter))
        {
            parts.Add($"السنة: {YearFilter}");
        }

        if (IsSpecificDropdownFilter(MonthFilter))
        {
            parts.Add($"الشهر: {MonthFilter}");
        }

        if (CaseAgingHelper.IsSpecificAgingFilter(AgingFilter))
        {
            parts.Add($"عمر النشطة: {AgingFilter}");
        }

        if (_activeQuickFilterChip == QuickFilterChipMode.Active)
        {
            parts.Add("النطاق السريع: الشكاوى النشطة");
        }

        return parts.Count > 0 ? string.Join(" | ", parts) : "جميع الشكاوى";
    }

    public static List<Case> SortCaseList(IEnumerable<Case> source, string? sortBy)
    {
        return sortBy switch
        {
            "تاريخ الإنشاء (الأحدث)" => source.OrderByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList(),
            "تاريخ الإنشاء (الأقدم)" => source.OrderBy(c => c.CreatedDate).ThenBy(c => c.Id).ToList(),
            "رقم الشكوى" => source.OrderByDescending(c => c.CaseNumber ?? string.Empty, StringComparer.Ordinal).ThenByDescending(c => c.Id).ToList(),
            "اسم العميل" => source.OrderBy(c => c.CustomerName).ToList(),
            "رقم المشترك" => source.OrderBy(c => c.SubscriberNumber ?? "").ToList(),
            "حالة الشكوى" or "حالة المشكلة" => source.OrderBy(c => c.Status).ToList(),
            "الأولوية" => source.OrderBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
            "الموظف المسؤول" => source
                .OrderBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployee?.Name) ? 1 : 0)
                .ThenBy(c => c.ResponsibleEmployee?.Name ?? string.Empty)
                .ThenByDescending(c => c.CreatedDate)
                .ToList(),
            "التصنيف" => source.OrderBy(c => c.Category?.CategoryName).ToList(),
            _ => source.OrderByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList()
        };
    }

    public static List<Case> SortCaseListForMonthlyGrouping(IEnumerable<Case> source, string? sortBy)
    {
        var grouped = source.OrderByDescending(c => CaseNumberHelper.GetMonthGroupKey(c.CreatedDate), StringComparer.Ordinal);
        return sortBy switch
        {
            "تاريخ الإنشاء (الأحدث)" => grouped.ThenByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList(),
            "تاريخ الإنشاء (الأقدم)" => grouped.ThenBy(c => c.CreatedDate).ThenBy(c => c.Id).ToList(),
            "رقم الشكوى" => grouped.ThenByDescending(c => c.CaseNumber ?? string.Empty, StringComparer.Ordinal).ThenByDescending(c => c.Id).ToList(),
            "اسم العميل" => grouped.ThenBy(c => c.CustomerName).ToList(),
            "رقم المشترك" => grouped.ThenBy(c => c.SubscriberNumber ?? "").ToList(),
            "حالة الشكوى" or "حالة المشكلة" => grouped.ThenBy(c => c.Status).ToList(),
            "الأولوية" => grouped.ThenBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
            "الموظف المسؤول" => grouped
                .ThenBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployee?.Name) ? 1 : 0)
                .ThenBy(c => c.ResponsibleEmployee?.Name ?? string.Empty)
                .ThenByDescending(c => c.CreatedDate)
                .ToList(),
            "التصنيف" => grouped.ThenBy(c => c.Category?.CategoryName).ToList(),
            _ => grouped.ThenByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList()
        };
    }

    public static List<CaseListItem> SortCaseListItems(IEnumerable<CaseListItem> source, string? sortBy)
    {
        return sortBy switch
        {
            "تاريخ الإنشاء (الأحدث)" => source.OrderByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList(),
            "تاريخ الإنشاء (الأقدم)" => source.OrderBy(c => c.CreatedDate).ThenBy(c => c.Id).ToList(),
            "رقم الشكوى" => source.OrderByDescending(c => c.CaseNumber ?? string.Empty, StringComparer.Ordinal).ThenByDescending(c => c.Id).ToList(),
            "اسم العميل" => source.OrderBy(c => c.CustomerName).ToList(),
            "رقم المشترك" => source.OrderBy(c => c.SubscriberNumber ?? "").ToList(),
            "حالة الشكوى" or "حالة المشكلة" => source.OrderBy(c => c.Status).ToList(),
            "الأولوية" => source.OrderBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
            "الموظف المسؤول" => source
                .OrderBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployeeName) ? 1 : 0)
                .ThenBy(c => c.ResponsibleEmployeeName ?? string.Empty)
                .ThenByDescending(c => c.CreatedDate)
                .ToList(),
            "التصنيف" => source.OrderBy(c => c.CategoryName).ToList(),
            _ => source.OrderByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList()
        };
    }

    public static List<CaseListItem> SortCaseListItemsForMonthlyGrouping(IEnumerable<CaseListItem> source, string? sortBy)
    {
        var grouped = source.OrderByDescending(c => CaseNumberHelper.GetMonthGroupKey(c.CreatedDate), StringComparer.Ordinal);
        return sortBy switch
        {
            "تاريخ الإنشاء (الأحدث)" => grouped.ThenByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList(),
            "تاريخ الإنشاء (الأقدم)" => grouped.ThenBy(c => c.CreatedDate).ThenBy(c => c.Id).ToList(),
            "رقم الشكوى" => grouped.ThenByDescending(c => c.CaseNumber ?? string.Empty, StringComparer.Ordinal).ThenByDescending(c => c.Id).ToList(),
            "اسم العميل" => grouped.ThenBy(c => c.CustomerName).ToList(),
            "رقم المشترك" => grouped.ThenBy(c => c.SubscriberNumber ?? "").ToList(),
            "حالة الشكوى" or "حالة المشكلة" => grouped.ThenBy(c => c.Status).ToList(),
            "الأولوية" => grouped.ThenBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
            "الموظف المسؤول" => grouped
                .ThenBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployeeName) ? 1 : 0)
                .ThenBy(c => c.ResponsibleEmployeeName ?? string.Empty)
                .ThenByDescending(c => c.CreatedDate)
                .ToList(),
            "التصنيف" => grouped.ThenBy(c => c.CategoryName).ToList(),
            _ => grouped.ThenByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList()
        };
    }
}
