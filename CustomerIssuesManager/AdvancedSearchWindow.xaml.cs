using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CustomerIssuesManager
{
    public partial class AdvancedSearchWindow : Window
    {
        private readonly ICaseService _caseService;
        private readonly NotificationService _notificationService;
        private bool _hasSearched;

        public List<Case> SearchResults { get; private set; } = new();
        public Case? SelectedCase { get; private set; }

        public AdvancedSearchWindow(ICaseService caseService)
            : this(caseService, testResources: null)
        {
        }

        internal AdvancedSearchWindow(ICaseService caseService, ResourceDictionary? testResources)
        {
            if (testResources != null)
            {
                Resources.MergedDictionaries.Add(testResources);
            }

            using (StaTestResourceContext.Push(testResources))
            {
                InitializeComponent();
            }

            _caseService = caseService;
            _notificationService = new NotificationService(this);

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += AdvancedSearchWindow_Loaded;
            PreviewKeyDown += AdvancedSearchWindow_PreviewKeyDown;
        }

        private async void AdvancedSearchWindow_Loaded(object sender, RoutedEventArgs e)
        {
            WindowBoundsHelper.ClampToWorkArea(this);
            UpdateResultsView();
            await LoadComboBoxData();
        }

        private void AdvancedSearchWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (IsAnyComboDropDownOpen())
                {
                    return;
                }

                e.Handled = true;
                CloseWithDialogResult(false);
            }
        }

        private bool IsAnyComboDropDownOpen()
        {
            return (StatusComboBox?.IsDropDownOpen ?? false)
                || (CategoryComboBox?.IsDropDownOpen ?? false)
                || (EmployeeComboBox?.IsDropDownOpen ?? false)
                || (YearComboBox?.IsDropDownOpen ?? false)
                || (MonthComboBox?.IsDropDownOpen ?? false)
                || (AgingBucketComboBox?.IsDropDownOpen ?? false)
                || (DateFieldComboBox?.IsDropDownOpen ?? false);
        }

        public async Task ReloadAfterDatabaseRestoreAsync()
        {
            _hasSearched = false;
            SearchResults = new List<Case>();
            SelectedCase = null;
            UpdateResultsView();
            await LoadComboBoxData();
        }

        public async Task RefreshCategoriesAsync()
        {
            try
            {
                var previousSelection = CategoryComboBox.SelectedItem as string;
                var allCategories = (await _caseService.GetAllCategoriesAsync()).ToList();
                var filterOptions = CategoryPickerOption.BuildFilterOptions(allCategories);

                await Dispatcher.InvokeAsync(() =>
                {
                    CategoryComboBox.ItemsSource = filterOptions;
                    if (!string.IsNullOrWhiteSpace(previousSelection) && filterOptions.Contains(previousSelection))
                    {
                        CategoryComboBox.SelectedItem = previousSelection;
                    }
                    else
                    {
                        CategoryComboBox.SelectedIndex = 0;
                    }
                });
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"تعذر تحديث قائمة التصنيفات: {ex.Message}", NotificationType.Warning);
            }
        }

        private async Task LoadComboBoxData()
        {
            using var _ = BusyScope.Enter(SearchButton, ClearButton);
            try
            {
                var years = (await _caseService.GetAvailableYearsAsync()).ToList();
                years.Insert(0, "الكل");
                YearComboBox.ItemsSource = years;
                YearComboBox.SelectedIndex = 0;

                MonthComboBox.ItemsSource = CaseNumberHelper.GetMonthFilterOptions().ToList();
                MonthComboBox.SelectedIndex = 0;

                AgingBucketComboBox.ItemsSource = CaseAgingHelper.FilterOptions.ToList();
                AgingBucketComboBox.SelectedIndex = 0;

                var categories = (await _caseService.GetAvailableCategoriesAsync()).ToList();
                categories.Insert(0, "الكل");
                CategoryComboBox.ItemsSource = categories;
                CategoryComboBox.SelectedIndex = 0;

                var statuses = (await _caseService.GetAvailableStatusesAsync()).ToList();
                statuses.Insert(0, "الكل");
                StatusComboBox.ItemsSource = statuses;
                StatusComboBox.SelectedIndex = 0;

                var employees = (await _caseService.GetAvailableEmployeesAsync()).ToList();
                employees.Insert(0, "الكل");
                EmployeeComboBox.ItemsSource = employees;
                EmployeeComboBox.SelectedIndex = 0;

                DateFieldComboBox.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تحميل البيانات: {ex.Message}", NotificationType.Error);
            }
        }

        private void UpdateResultsView()
        {
            ResultsDataGrid.ItemsSource = null;

            if (!_hasSearched)
            {
                ResultsStatusTextBlock.Text = "جاهز للبحث";
                if (TryFindResource("IconSearchGeometry") is System.Windows.Media.Geometry searchGeom)
                {
                    ResultsEmptyStateIconPath.Data = searchGeom;
                }
                ResultsEmptyStateTitleTextBlock.Text = "لم يتم تنفيذ بحث بعد";
                ResultsEmptyStateHintTextBlock.Text = "أدخل معايير البحث بالأعلى واضغط على «بحث» لعرض النتائج هنا.";
                ResultsEmptyStatePanel.Visibility = Visibility.Visible;
                ApplyResultsButton.IsEnabled = false;
                return;
            }

            if (SearchResults.Count == 0)
            {
                ResultsStatusTextBlock.Text = "لا توجد نتائج مطابقة";
                if (TryFindResource("IconEmptyListGeometry") is System.Windows.Media.Geometry emptyGeom)
                {
                    ResultsEmptyStateIconPath.Data = emptyGeom;
                }
                ResultsEmptyStateTitleTextBlock.Text = "لم يتم العثور على نتائج مطابقة لمعايير البحث الحالية";
                ResultsEmptyStateHintTextBlock.Text = "جرّب تخفيف المعايير أو اضغط على «مسح» ثم حاول مرة أخرى.";
                ResultsEmptyStatePanel.Visibility = Visibility.Visible;
                ApplyResultsButton.IsEnabled = false;
                return;
            }

            ResultsDataGrid.ItemsSource = SearchResults.ToList();
            ResultsStatusTextBlock.Text = $"تم العثور على {SearchResults.Count} شكوى";
            ResultsEmptyStatePanel.Visibility = Visibility.Collapsed;
            ApplyResultsButton.IsEnabled = true;
        }

        private void StatusComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (StatusComboBox.SelectedItem is string selectedStatus)
            {
                System.Diagnostics.Debug.WriteLine($"AdvancedSearchWindow - StatusComboBox selection changed to: {selectedStatus}");
            }
        }

        private async void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var criteria = new SearchCriteria
                {
                    CaseNumber = CaseNumberTextBox.Text.Trim(),
                    CustomerName = CustomerNameTextBox.Text.Trim(),
                    Title = TitleTextBox.Text.Trim(),
                    SubscriberNumber = SubscriberNumberFormatter.StripSlashes(SubscriberNumberTextBox.Text),
                    Phone = PhoneTextBox.Text.Trim(),
                    Address = AddressTextBox.Text.Trim(),
                    ProblemDescription = ProblemDescriptionTextBox.Text.Trim(),
                    ActionsTaken = ActionsTakenTextBox.Text.Trim(),
                    CorrespondenceText = CorrespondenceTextBox.Text.Trim(),
                    AttachmentText = AttachmentTextBox.Text.Trim()
                };

                if (StatusComboBox.SelectedItem is string selectedStatus && selectedStatus != "الكل")
                {
                    criteria.Status = selectedStatus;
                }

                if (CategoryComboBox.SelectedItem is string selectedCategory && selectedCategory != "الكل")
                {
                    criteria.Category = selectedCategory;
                }

                if (EmployeeComboBox.SelectedItem is string selectedEmployee && selectedEmployee != "الكل")
                {
                    criteria.EmployeeName = selectedEmployee;
                }

                if (YearComboBox.SelectedItem is string selectedYear && selectedYear != "الكل")
                {
                    if (int.TryParse(selectedYear, out int year))
                    {
                        criteria.Year = year;
                    }
                }

                if (MonthComboBox.SelectedItem is string selectedMonth &&
                    CaseNumberHelper.TryParseMonthFilter(selectedMonth, out int month))
                {
                    criteria.Month = month;
                }

                if (AgingBucketComboBox.SelectedItem is string selectedAging &&
                    CaseAgingHelper.IsSpecificAgingFilter(selectedAging))
                {
                    criteria.AgingBucket = selectedAging;
                }

                if (DateFieldComboBox.SelectedItem is ComboBoxItem selectedDateField)
                {
                    criteria.DateField = selectedDateField.Tag?.ToString();
                }

                List<Case> results;
                using (BusyScope.Enter(SearchButton, ClearButton, CancelButton))
                {
                    ResultsStatusTextBlock.Text = "جاري البحث...";
                    results = (await _caseService.SearchCasesComprehensiveAsync(criteria)).ToList();
                }

                _hasSearched = true;
                SearchResults = results;
                SelectedCase = null;
                UpdateResultsView();

                if (SearchResults.Count > 0)
                {
                    _notificationService.ShowNotification($"تم العثور على {SearchResults.Count} شكوى", NotificationType.Success);
                }
                else
                {
                    _notificationService.ShowNotification("لم يتم العثور على نتائج مطابقة", NotificationType.Info);
                }
            }
            catch (Exception ex)
            {
                UpdateResultsView();
                _notificationService.ShowNotification($"خطأ في البحث: {ex.Message}", NotificationType.Error);
            }
        }

        private void ApplyResultsButton_Click(object sender, RoutedEventArgs e)
        {
            if (SearchResults.Count == 0)
            {
                return;
            }

            SelectedCase = null;
            CloseWithDialogResult(true);
        }

        private void ResultsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (ResultsDataGrid.SelectedItem is Case selectedCase && SearchResults.Count > 0)
            {
                SelectedCase = selectedCase;
                CloseWithDialogResult(true);
            }
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            CaseNumberTextBox.Clear();
            CustomerNameTextBox.Clear();
            TitleTextBox.Clear();
            SubscriberNumberTextBox.Clear();
            PhoneTextBox.Clear();
            AddressTextBox.Clear();
            ProblemDescriptionTextBox.Clear();
            ActionsTakenTextBox.Clear();
            CorrespondenceTextBox.Clear();
            AttachmentTextBox.Clear();

            if (YearComboBox.Items.Count > 0) YearComboBox.SelectedIndex = 0;
            if (MonthComboBox.Items.Count > 0) MonthComboBox.SelectedIndex = 0;
            if (AgingBucketComboBox.Items.Count > 0) AgingBucketComboBox.SelectedIndex = 0;
            if (CategoryComboBox.Items.Count > 0) CategoryComboBox.SelectedIndex = 0;
            if (StatusComboBox.Items.Count > 0) StatusComboBox.SelectedIndex = 0;
            if (EmployeeComboBox.Items.Count > 0) EmployeeComboBox.SelectedIndex = 0;
            if (DateFieldComboBox.Items.Count > 0) DateFieldComboBox.SelectedIndex = 0;

            _hasSearched = false;
            SearchResults = new List<Case>();
            SelectedCase = null;
            UpdateResultsView();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CloseWithDialogResult(false);
        }

        private void CloseWithDialogResult(bool result)
        {
            try
            {
                DialogResult = result;
            }
            catch (InvalidOperationException)
            {
                // Window is not shown as dialog, just close it
            }
            Close();
        }

    }
}
