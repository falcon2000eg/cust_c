using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class MainWindow
    {
        private async Task LoadYearsAsync()
        {
            try
            {
                var years = await _listFilterViewModel.LoadYearsAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    _isUpdatingFilters = true;
                    try
                    {
                        YearComboBox.Items.Clear();
                        YearComboBox.Items.Add(CaseFilterHelper.AllSentinel);
                        foreach (var year in years)
                        {
                            YearComboBox.Items.Add(year);
                        }
                        YearComboBox.SelectedIndex = 0;
                    }
                    finally
                    {
                        _isUpdatingFilters = false;
                    }
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل السنوات", ex));
            }
        }

        private async Task LoadMonthsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (MonthComboBox == null)
                {
                    return;
                }

                _isUpdatingFilters = true;
                try
                {
                    MonthComboBox.ItemsSource = CaseNumberHelper.GetMonthFilterOptions().ToList();
                    MonthComboBox.SelectedIndex = 0;
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private async Task LoadSortOptionsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _isUpdatingFilters = true;
                try
                {
                    SortComboBox.Items.Clear();
                    foreach (var option in CaseListFilterViewModel.SortOptions)
                    {
                        SortComboBox.Items.Add(option);
                    }
                    SortComboBox.SelectedIndex = 0;
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private async Task LoadSearchTypeOptionsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _isUpdatingFilters = true;
                try
                {
                    SearchTypeComboBox.ItemsSource = CaseListFilterViewModel.SearchTypeOptions.ToList();
                    SearchTypeComboBox.SelectedIndex = 0;

                    if (AgingFilterComboBox != null)
                    {
                        AgingFilterComboBox.ItemsSource = CaseAgingHelper.FilterOptions.ToList();
                        AgingFilterComboBox.SelectedIndex = 0;
                    }

                    UpdateQuickSearchPlaceholder();
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private async Task LoadAllCasesAsync()
        {
            try
            {
                var items = await _listFilterViewModel.LoadCaseListItemsAsync();
                var sqlCounts = await _listFilterViewModel.LoadQuickFilterChipCountsAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    RefreshResponsibleEmployeeFilterOptions();
                    ApplyQuickFilterChipCounts(sqlCounts);
                    UpdateCasesList();
                    _notificationService.ShowSuccess("تم تحميل البيانات بنجاح", $"تم تحميل {items.Count} شكوى بنجاح");
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل الشكاوى", ex));
            }
        }

        private async Task LoadEmployeesAsync()
        {
            try
            {
                var snapshot = await _listFilterViewModel.LoadEmployeesAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    CreatedByComboBox.ItemsSource = new List<Employee>(snapshot.AllEmployees);
                    ModifiedByComboBox.ItemsSource = new List<Employee>(snapshot.AllEmployees);
                    SolvedByComboBox.ItemsSource = new List<Employee>(snapshot.AllEmployees);

                    if (_editorViewModel.SelectedCase != null)
                    {
                        SetResponsibleEmployeePicker(
                            _editorViewModel.SelectedCase.ResponsibleEmployeeId,
                            _editorViewModel.SelectedCase.ResponsibleEmployee);
                    }
                    else
                    {
                        ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
                        try
                        {
                            ResponsibleEmployeeComboBox.ItemsSource = EmployeePickerOption.BuildOptions(snapshot.ActiveEmployees);
                            ResponsibleEmployeeComboBox.SelectedItem = null;
                        }
                        finally
                        {
                            ResponsibleEmployeeComboBox.SelectionChanged += ResponsibleEmployeeComboBox_SelectionChanged;
                        }
                    }

                    RefreshResponsibleEmployeeFilterOptions();
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل بيانات الموظفين", ex));
            }
        }

        private void RefreshResponsibleEmployeeFilterOptions()
        {
            if (ResponsibleEmployeeFilterComboBox == null)
            {
                return;
            }

            var previousSelection = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);
            var filterOptions = _listFilterViewModel.BuildResponsibleEmployeeFilterOptionsFromItems();

            _isUpdatingFilters = true;
            try
            {
                ResponsibleEmployeeFilterComboBox.ItemsSource = filterOptions;
                if (!string.IsNullOrWhiteSpace(previousSelection) && filterOptions.Contains(previousSelection))
                {
                    ResponsibleEmployeeFilterComboBox.SelectedItem = previousSelection;
                }
                else
                {
                    ResponsibleEmployeeFilterComboBox.SelectedIndex = 0;
                }
            }
            finally
            {
                _isUpdatingFilters = false;
            }
        }

        private void SetResponsibleEmployeePicker(int? responsibleEmployeeId, Employee? responsibleEmployee)
        {
            if (ResponsibleEmployeeComboBox == null)
            {
                return;
            }

            var options = EmployeePickerOption.BuildOptions(
                _listFilterViewModel.ActiveEmployees,
                responsibleEmployeeId,
                responsibleEmployee,
                _listFilterViewModel.AllEmployees);

            ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
            try
            {
                ResponsibleEmployeeComboBox.ItemsSource = options;
                ResponsibleEmployeeComboBox.SelectedItem =
                    options.FirstOrDefault(o => o.Id == responsibleEmployeeId) ?? options[0];
            }
            finally
            {
                ResponsibleEmployeeComboBox.SelectionChanged += ResponsibleEmployeeComboBox_SelectionChanged;
            }
        }

        private void ResponsibleEmployeeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_editorViewModel.IsLoadingCase || _editorViewModel.SelectedCase == null)
            {
                return;
            }

            MarkUnsavedChanges();
        }

        private void ApplyCasesGrouping(ICollectionView? view)
        {
            if (view == null)
            {
                return;
            }

            using (view.DeferRefresh())
            {
                view.GroupDescriptions.Clear();
                if (_listFilterViewModel.IsMonthlyGroupingEnabled)
                {
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Case.CreatedDate), MonthGroupConverter));
                }
            }
        }

        private void UpdateQuickFilterChipCounts()
        {
            var counts = _listFilterViewModel.ComputeQuickFilterChipCounts();
            ApplyQuickFilterChipCounts(counts);
        }

        private void ApplyQuickFilterChipCounts(QuickFilterChipCounts counts)
        {
            if (ChipActiveButton == null || ChipUrgentButton == null || ChipCurrentMonthButton == null || ChipAllButton == null)
            {
                return;
            }

            ChipActiveButton.Content = $"النشطة ({counts.ActiveCount})";
            ChipUrgentButton.Content = $"عاجلة ({counts.UrgentCount})";
            ChipCurrentMonthButton.Content = $"الشهر الحالي ({counts.CurrentMonthCount})";
            ChipAllButton.Content = $"الكل ({counts.TotalCount})";

            UpdateQuickFilterChipStyles();
        }

        private void UpdateQuickFilterChipStyles()
        {
            if (ChipActiveButton == null || ChipUrgentButton == null || ChipCurrentMonthButton == null || ChipAllButton == null)
            {
                return;
            }

            var normalStyle = TryFindResource("QuickFilterChipStyle") as Style;
            var activeStyle = TryFindResource("QuickFilterChipActiveStyle") as Style;
            if (normalStyle == null || activeStyle == null)
            {
                return;
            }

            var mode = _listFilterViewModel.ActiveQuickFilterChip;
            ChipActiveButton.Style = mode == QuickFilterChipMode.Active ? activeStyle : normalStyle;
            ChipUrgentButton.Style = mode == QuickFilterChipMode.Urgent ? activeStyle : normalStyle;
            ChipCurrentMonthButton.Style = mode == QuickFilterChipMode.CurrentMonth ? activeStyle : normalStyle;
            ChipAllButton.Style = mode == QuickFilterChipMode.All ? activeStyle : normalStyle;
        }

        private void UpdateCasesList()
        {
            if (CasesListBox == null)
            {
                return;
            }

            SyncViewModelFromSidebarControls();
            int? targetSelectedId = _editorViewModel.SelectedCase?.Id
                ?? (CasesListBox.SelectedItem is CaseListItem selected ? selected.Id : null);
            var orderedSource = _listFilterViewModel.GetOrderedSourceCaseItems();

            _suppressSelectionChanged = true;
            try
            {
                CasesListBox.ItemsSource = null;
                CasesListBox.ItemsSource = orderedSource;

                ICollectionView? view = CollectionViewSource.GetDefaultView(CasesListBox.ItemsSource);
                if (_listFilterViewModel.AdvancedSearchCaseItems != null)
                {
                    ApplyCasesGrouping(view);
                    UpdateSearchResultsSummary(CasesListBox.Items.Count);
                    UpdateCasesEmptyState(CasesListBox.Items.Count);
                    UpdateFilterIndicators();
                }
                else
                {
                    ApplyCurrentFilters();
                }

                UpdateCasesCount(CasesListBox.Items.Count);

                if (targetSelectedId.HasValue)
                {
                    CasesListBox.SelectedItem = CasesListBox.Items.OfType<CaseListItem>().FirstOrDefault(c => c.Id == targetSelectedId.Value);
                }
                else
                {
                    CasesListBox.SelectedItem = null;
                }
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
        }

        private void UpdateCasesEmptyState(int displayedCount)
        {
            if (CasesEmptyStatePanel == null)
            {
                return;
            }

            var emptyState = _listFilterViewModel.BuildEmptyState(displayedCount);
            if (!emptyState.IsVisible)
            {
                CasesEmptyStatePanel.Visibility = Visibility.Collapsed;
                return;
            }

            CasesEmptyStateTitleTextBlock.Text = emptyState.Title;
            CasesEmptyStateHintTextBlock.Text = emptyState.Hint;
            CasesEmptyStatePanel.Visibility = Visibility.Visible;
        }


        // ============================================================
        // Sidebar Filtering, Search & Sorting Handlers
        // ============================================================
        private void MonthlyGroupingCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _isUpdatingFilters || _isRestoringDatabase || CasesListBox?.ItemsSource == null)
            {
                return;
            }

            UpdateCasesList();
        }

        private void ApplyQuickFilterChip(QuickFilterChipMode targetMode)
        {
            if (_isRestoringDatabase || _loadingService.IsLoading) return;

            _quickSearchDebounceTimer.Stop();
            SyncViewModelFromSidebarControls();
            _listFilterViewModel.ApplyQuickFilterChip(targetMode);
            SyncSidebarControlsFromViewModel();
            UpdateQuickFilterChipStyles();
            UpdateCasesList();
        }

        private void ChipActiveButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.Active);
        private void ChipUrgentButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.Urgent);
        private void ChipCurrentMonthButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.CurrentMonth);
        private void ChipAllButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.All);

        private void OnSidebarFilterChanged()
        {
            if (_isUpdatingFilters || _isRestoringDatabase) return;

            SyncViewModelFromSidebarControls();
            _listFilterViewModel.SyncQuickFilterChipFromDropdowns();
            UpdateQuickFilterChipStyles();

            if (_listFilterViewModel.AdvancedSearchResults != null)
            {
                _listFilterViewModel.AdvancedSearchResults = null;
                UpdateCasesList();
                return;
            }

            ApplyCurrentFilters();
        }

        private void UpdateQuickSearchPlaceholder()
        {
            if (QuickSearchPlaceholderTextBlock == null || QuickSearchBox == null) return;

            var hasText = !string.IsNullOrEmpty(QuickSearchBox.Text);
            QuickSearchPlaceholderTextBlock.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;

            _listFilterViewModel.SearchType = GetComboBoxSelectedText(SearchTypeComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.IncludeFullText = FullTextSearchCheckBox?.IsChecked == true;
            QuickSearchPlaceholderTextBlock.Text = _listFilterViewModel.GetQuickSearchPlaceholder();
        }

        private void QuickSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();

            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading)
            {
                _quickSearchDebounceTimer.Stop();
                return;
            }

            _quickSearchDebounceTimer.Stop();
            _quickSearchDebounceTimer.Start();
        }

        private void QuickSearchDebounceTimer_Tick(object? sender, EventArgs e)
        {
            _quickSearchDebounceTimer.Stop();
            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading) return;
            OnSidebarFilterChanged();
        }

        private async void QuickSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            e.Handled = true;
            _quickSearchDebounceTimer.Stop();
            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading || _editorViewModel.IsSaving || _editorViewModel.IsDeleting)
            {
                return;
            }

            OnSidebarFilterChanged();

            var displayed = GetCurrentlyDisplayedCaseItems();
            if (displayed.Count == 1)
            {
                try
                {
                    await SwitchToCaseAsync(displayed[0].Id);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في فتح الشكوى", ex.Message);
                }
            }
            else if (displayed.Count > 1)
            {
                var firstMatch = displayed[0];
                CasesListBox.ScrollIntoView(firstMatch);
                CasesListBox.Focus();
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (CasesListBox.ItemContainerGenerator.ContainerFromItem(firstMatch) is ListBoxItem container)
                    {
                        container.Focus();
                    }
                }, DispatcherPriority.Background);
            }
        }

        private void QuickSearchButton_Click(object sender, RoutedEventArgs e)
        {
            _quickSearchDebounceTimer.Stop();
            OnSidebarFilterChanged();
        }

        private void StatusFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void CategoryFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void PriorityFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void ResponsibleEmployeeFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void MonthComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void AgingFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void YearComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();

        private void SearchTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();
            OnSidebarFilterChanged();
        }

        private void FullTextSearchCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();
            OnSidebarFilterChanged();
        }

        private async void CustomersRegistryButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var customersWindow = _serviceProvider.GetRequiredService<CustomersWindow>();
                customersWindow.Owner = this;
                customersWindow.ShowDialog();
                if (customersWindow.HasChanges)
                {
                    await RefreshCasesPreservingFiltersAsync(StatusReady, selectCaseId: _editorViewModel.SelectedCase?.Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في فتح سجل المشتركين", ex.Message);
            }
        }

        private async void ViewSubscriberProfileButton_Click(object sender, RoutedEventArgs e)
        {
            var rawSub = SubscriberNumberTextBox?.Text?.Trim();
            if (string.IsNullOrWhiteSpace(rawSub)) return;

            try
            {
                var profileWindow = _serviceProvider.GetRequiredService<SubscriberProfileWindow>();
                profileWindow.Owner = this;
                var selectedCase = _editorViewModel.SelectedCase;
                if (selectedCase?.CustomerId is int cid && cid > 0 &&
                    string.Equals(
                        SubscriberNumberFormatter.NormalizeForLookup(rawSub),
                        SubscriberNumberFormatter.NormalizeForLookup(selectedCase.SubscriberNumber),
                        StringComparison.Ordinal))
                {
                    profileWindow.InitializeForCustomerId(cid, rawSub);
                }
                else
                {
                    profileWindow.InitializeForSubscriberNumber(rawSub);
                }

                profileWindow.ShowDialog();
                if (profileWindow.HasChanges)
                {
                    await RefreshCasesPreservingFiltersAsync(StatusReady, selectCaseId: selectedCase?.Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في فتح ملف المشترك", ex.Message);
            }
        }

        private void ApplyCurrentFilters()
        {
            if (_isUpdatingFilters || _isRestoringDatabase || CasesListBox?.ItemsSource == null) return;

            ICollectionView? view = CollectionViewSource.GetDefaultView(CasesListBox.ItemsSource);
            if (view == null) return;

            SyncViewModelFromSidebarControls();

            using (view.DeferRefresh())
            {
                view.GroupDescriptions.Clear();
                if (_listFilterViewModel.IsMonthlyGroupingEnabled)
                {
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Case.CreatedDate), MonthGroupConverter));
                }

                view.Filter = _listFilterViewModel.HasCollectionFilterPredicate()
                    ? _listFilterViewModel.BuildCompiledCollectionFilterPredicate()
                    : null;
            }

            var displayedCount = CasesListBox.Items.Count;
            UpdateSearchResultsSummary(displayedCount);
            UpdateCasesCount(displayedCount);
            UpdateCasesEmptyState(displayedCount);
            UpdateFilterIndicators();
        }

        private void UpdateFilterIndicators()
        {
            SyncViewModelFromSidebarControls();

            if (AdvancedFiltersExpander != null)
            {
                AdvancedFiltersExpander.Header = _listFilterViewModel.GetAdvancedFiltersHeader();
            }

            if (ClearFiltersButton != null)
            {
                ClearFiltersButton.IsEnabled = _listFilterViewModel.HasAnyActiveFilter();
            }
        }

        private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRestoringDatabase) return;

            _quickSearchDebounceTimer.Stop();
            _listFilterViewModel.ClearAllFilters();
            SyncSidebarControlsFromViewModel();
            UpdateQuickFilterChipStyles();
            UpdateCasesList();
            UpdateFilterIndicators();
        }

        private void UpdateSearchResultsSummary(int resultCount)
        {
            if (SearchResultsSummary != null)
            {
                SearchResultsSummary.Text = _listFilterViewModel.BuildSearchResultsSummary(resultCount);
            }
        }

        private async void YearlyNumberSearch_Click(object sender, RoutedEventArgs e)
        {
            var yearlyNumber = YearlyNumberSearchBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(yearlyNumber) ||
                string.Equals(yearlyNumber, YearlySearchPlaceholder, StringComparison.Ordinal))
            {
                _notificationService.ShowWarning("يرجى إدخال رقم سنوي للبحث (مثال: 2024-0001)");
                return;
            }

            try
            {
                List<Correspondence> correspondences = new();
                using (BusyScope.Enter(YearlyNumberSearchButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    correspondences = await _listFilterViewModel.SearchCorrespondencesByYearlyNumberAsync(yearlyNumber);
                }, "جاري البحث...");

                if (correspondences.Count > 0)
                {
                    var resultMessage = $"تم العثور على {correspondences.Count} مراسلة بالرقم السنوي: {yearlyNumber}\n\n";
                    foreach (var correspondence in correspondences.Take(10))
                    {
                        var subjectSuffix = string.IsNullOrWhiteSpace(correspondence.Subject)
                            ? string.Empty
                            : $" - {correspondence.Subject.Trim()}";
                        var formattedSentDate = DateDisplayFormatter.FormatDate(correspondence.SentDate);
                        resultMessage += $"• {correspondence.YearlySequenceNumber} - {correspondence.Case?.CustomerName}{subjectSuffix} - {formattedSentDate}\n";
                    }

                    if (correspondences.Count > 10)
                    {
                        resultMessage += $"\n... و {correspondences.Count - 10} مراسلة أخرى";
                    }

                    WpfMessageBox.Show(resultMessage, "نتائج البحث بالرقم السنوي", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    _notificationService.ShowWarning($"لم يتم العثور على مراسلات بالرقم السنوي: {yearlyNumber}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("البحث بالرقم السنوي", ex);
            }
        }

        private async void CasesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionChanged || _isRestoringDatabase) return;

            if (CasesListBox.SelectedItem is CaseListItem selectedCase)
            {
                try
                {
                    await SwitchToCaseAsync(selectedCase.Id);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في تحميل بيانات الشكوى", ex.Message);
                }
            }
        }

        private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingFilters || _isRestoringDatabase) return;

            var sortBy = GetComboBoxSelectedText(SortComboBox);
            if (!string.IsNullOrEmpty(sortBy))
            {
                _listFilterViewModel.SortBy = sortBy;
                _listFilterViewModel.ApplyCurrentSort();
                UpdateCasesList();
            }
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e) => await SaveFromButtonOrShortcutAsync();

        private async void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى للطباعة");
                return;
            }

            try
            {
                var fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase);
                var previewWindow = new PrintPreviewWindow(_exportPrintCoordinator.PrintService, fullCase) { Owner = this };
                previewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في طباعة التقرير", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshData();

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var settingsWindow = _serviceProvider.GetRequiredService<SettingsWindow>();
                settingsWindow.Owner = this;
                settingsWindow.ShowDialog();
                RefreshExternalBackupReminder();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة الإعدادات", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

    }
}
