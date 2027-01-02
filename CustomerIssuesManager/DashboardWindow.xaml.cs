using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfCursors = System.Windows.Input.Cursors;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class DashboardWindow : Window
    {
        private readonly ICaseService _caseService;
        private readonly ICaseStatisticsService _caseStatisticsService;
        private readonly ICaseExportService _caseExportService;
        private readonly ICorrespondenceService _correspondenceService;
        private readonly IPdfReportService _pdfReportService;
        private readonly IWordExportService _wordExportService;
        private readonly IPrintService _printService;
        private readonly IServiceProvider _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly NotificationService? _notificationService;
        private CaseStatistics? _latestStatistics;
        private bool _isOpeningCase;
        private bool _forceClosing;
        private bool _isClosingWithExitBackup;

        public DashboardWindow(
            ICaseService caseService,
            ICaseStatisticsService caseStatisticsService,
            ICaseExportService caseExportService,
            ICorrespondenceService correspondenceService,
            IPdfReportService pdfReportService,
            IWordExportService wordExportService,
            IPrintService printService,
            IServiceProvider serviceProvider)
            : this(
                caseService,
                caseStatisticsService,
                caseExportService,
                correspondenceService,
                pdfReportService,
                wordExportService,
                printService,
                serviceProvider,
                appResources: null)
        {
        }

        internal DashboardWindow(
            ICaseService caseService,
            ICaseStatisticsService caseStatisticsService,
            ICaseExportService caseExportService,
            ICorrespondenceService correspondenceService,
            IPdfReportService pdfReportService,
            IWordExportService wordExportService,
            IPrintService printService,
            IServiceProvider serviceProvider,
            ResourceDictionary? appResources)
        {
            try
            {
                if (appResources != null)
                {
                    Resources.MergedDictionaries.Add(appResources);
                }

                using (StaTestResourceContext.Push(appResources))
                {
                    InitializeComponent();
                }

                _caseService = caseService;
                _caseStatisticsService = caseStatisticsService;
                _caseExportService = caseExportService;
                _correspondenceService = correspondenceService;
                _pdfReportService = pdfReportService;
                _wordExportService = wordExportService;
                _printService = printService;
                _serviceProvider = serviceProvider;
                _currentUserSession = serviceProvider.GetService<ICurrentUserSession>();
                _notificationService = new NotificationService(this);

                if (_currentUserSession != null)
                {
                    _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
                }

                ApplyCurrentUserAndPermissions();
                
                this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
                this.Loaded += DashboardWindow_Loaded;
                this.Closing += DashboardWindow_Closing;
                this.Closed += DashboardWindow_Closed;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DashboardWindow constructor error: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Stack trace: {ex.StackTrace}");
                System.Windows.MessageBox.Show($"خطأ في إنشاء النافذة: {ex.Message}", "خطأ", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                throw;
            }
        }

        public void PrepareForForceCloseWithoutShutdown()
        {
            _forceClosing = true;
        }

        private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.CheckAccess())
            {
                ApplyCurrentUserAndPermissions();
            }
            else
            {
                Dispatcher.InvokeAsync(ApplyCurrentUserAndPermissions);
            }
        }

        private bool IsCurrentUserAdmin()
        {
            return _currentUserSession?.IsAdmin ?? EmployeeRoles.IsAdmin(App.CurrentUser?.Role);
        }

        private bool EnsureAdminOrShowDenied()
        {
            if (IsCurrentUserAdmin())
            {
                return true;
            }

            WpfMessageBox.Show(
                CurrentUserSession.AdminOnlyErrorMessage,
                "صلاحيات غير كافية",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        private void ApplyCurrentUserAndPermissions()
        {
            var user = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            var isAdmin = IsCurrentUserAdmin();

            if (CurrentUserNameLabel != null)
            {
                CurrentUserNameLabel.Text = user != null
                    ? user.Name
                    : "نظام إدارة شكاوى العملاء";
            }

            if (CurrentUserRoleBadgeTextBlock != null)
            {
                CurrentUserRoleBadgeTextBlock.Text = EmployeeRoles.GetArabicDisplayName(user?.Role);
            }

            if (CurrentUserRoleBadgeBorder != null)
            {
                var brushKey = isAdmin ? "AccentBrush" : "SecondaryBrush";
                if (TryFindResource(brushKey) is System.Windows.Media.Brush brush)
                {
                    CurrentUserRoleBadgeBorder.Background = brush;
                }
            }

            var adminVisibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
            if (AdminMenuSeparator != null)
            {
                AdminMenuSeparator.Visibility = adminVisibility;
            }

            if (OpenEmployeesMenuItem != null)
            {
                OpenEmployeesMenuItem.Visibility = adminVisibility;
                OpenEmployeesMenuItem.IsEnabled = isAdmin;
            }

            if (OpenCategoriesMenuItem != null)
            {
                OpenCategoriesMenuItem.Visibility = adminVisibility;
                OpenCategoriesMenuItem.IsEnabled = isAdmin;
            }

            if (OpenLookupsMenuItem != null)
            {
                OpenLookupsMenuItem.Visibility = adminVisibility;
                OpenLookupsMenuItem.IsEnabled = isAdmin;
            }

            if (OpenAuditLogMenuItem != null)
            {
                OpenAuditLogMenuItem.Visibility = adminVisibility;
                OpenAuditLogMenuItem.IsEnabled = isAdmin;
            }

            if (OpenRecycleBinMenuItem != null)
            {
                OpenRecycleBinMenuItem.Visibility = adminVisibility;
                OpenRecycleBinMenuItem.IsEnabled = isAdmin;
            }

            if (OpenExcelImportMenuItem != null)
            {
                OpenExcelImportMenuItem.Visibility = adminVisibility;
                OpenExcelImportMenuItem.IsEnabled = isAdmin;
            }

            if (OpenSettingsMenuItem != null)
            {
                OpenSettingsMenuItem.Visibility = adminVisibility;
                OpenSettingsMenuItem.IsEnabled = isAdmin;
            }

            if (BackupWarningOpenSettingsButton != null)
            {
                BackupWarningOpenSettingsButton.Visibility = adminVisibility;
                BackupWarningOpenSettingsButton.IsEnabled = isAdmin;
            }
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void DashboardWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_forceClosing)
            {
                return;
            }

            if (_isClosingWithExitBackup)
            {
                e.Cancel = true;
                return;
            }

            if (System.Windows.Application.Current is App currentApp &&
                currentApp.ShouldRunGracefulExitBackupOnWindowClose(this))
            {
                e.Cancel = true;
                _isClosingWithExitBackup = true;
                _ = RunExitBackupAndCloseAsync(currentApp);
            }
        }

        private async Task RunExitBackupAndCloseAsync(App currentApp)
        {
            try
            {
                await currentApp.RunGracefulExitBackupAsync(this);
            }
            finally
            {
                _forceClosing = true;
                await Dispatcher.InvokeAsync(Close);
            }
        }

        private void DashboardWindow_Closed(object? sender, EventArgs e)
        {
            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
            }

            System.Diagnostics.Debug.WriteLine($"DashboardWindow closed (forceClosing={_forceClosing})");
        }

        private async void DashboardWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                WindowBoundsHelper.ClampToWorkArea(this);
                System.Diagnostics.Debug.WriteLine("DashboardWindow_Loaded started");

                using (BusyScope.Enter(RefreshButton))
                {
                    await LoadStatistics();
                    await LoadActiveCases();
                    await LoadPendingCorrespondencesCountAsync();
                    RefreshBackupHealthBanner();
                }

                System.Diagnostics.Debug.WriteLine("DashboardWindow_Loaded completed successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DashboardWindow_Loaded error: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Stack trace: {ex.StackTrace}");

                System.Windows.MessageBox.Show($"خطأ في تحميل البيانات:\n{ex.Message}", "خطأ", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private async Task LoadStatistics()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("LoadStatistics: Starting to get case statistics");
                
                // Add a small delay to ensure the UI is ready
                await Task.Delay(50);
                
                var statistics = await _caseStatisticsService.GetCaseStatisticsAsync();
                System.Diagnostics.Debug.WriteLine("LoadStatistics: Got case statistics successfully");
                
                if (statistics == null)
                {
                    System.Diagnostics.Debug.WriteLine("LoadStatistics: Statistics is null");
                    _notificationService?.ShowWarning("لا يمكن تحميل الإحصائيات");
                    return;
                }

                _latestStatistics = statistics;

                System.Diagnostics.Debug.WriteLine("LoadStatistics: Updating UI elements");
                
                // Use Dispatcher to ensure UI updates happen on the UI thread
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        // Update basic statistics with null checks
                        if (TotalCasesLabel != null) TotalCasesLabel.Text = statistics.TotalCases.ToString();
                        if (NewCasesLabel != null) NewCasesLabel.Text = statistics.NewCases.ToString();
                        if (InProgressLabel != null) InProgressLabel.Text = statistics.InProgressCases.ToString();
                        if (SolvedLabel != null) SolvedLabel.Text = statistics.SolvedCases.ToString();
                        if (ClosedLabel != null) ClosedLabel.Text = statistics.ClosedCases.ToString();
                        if (ActiveCasesLabel != null) ActiveCasesLabel.Text = statistics.ActiveCases.ToString();

                        // Update additional statistics
                        if (CasesThisMonthLabel != null) CasesThisMonthLabel.Text = statistics.CasesThisMonth.ToString();
                        if (CasesThisYearLabel != null) CasesThisYearLabel.Text = statistics.CasesThisYear.ToString();
                        if (TotalAttachmentsLabel != null) TotalAttachmentsLabel.Text = statistics.TotalAttachments.ToString();
                        if (TotalCorrespondencesLabel != null) TotalCorrespondencesLabel.Text = statistics.TotalCorrespondences.ToString();
                        if (TotalCustomersLabel != null) TotalCustomersLabel.Text = statistics.TotalCustomers.ToString();

                        // Update Aging distribution cards (UI-P1-7)
                        if (AgingUnderOneYearLabel != null) AgingUnderOneYearLabel.Text = statistics.ActiveCasesUnderOneYear.ToString();
                        if (AgingOneToThreeYearsLabel != null) AgingOneToThreeYearsLabel.Text = statistics.ActiveCasesOneToThreeYears.ToString();
                        if (AgingThreeToFiveYearsLabel != null) AgingThreeToFiveYearsLabel.Text = statistics.ActiveCasesThreeToFiveYears.ToString();
                        if (AgingOverFiveYearsLabel != null) AgingOverFiveYearsLabel.Text = statistics.ActiveCasesOverFiveYears.ToString();
                        if (AgingUnknownAgeBanner != null && AgingUnknownAgeLabel != null)
                        {
                            if (statistics.ActiveCasesUnknownAge > 0)
                            {
                                AgingUnknownAgeLabel.Text = $"شكاوى نشطة غير محددة التاريخ: {statistics.ActiveCasesUnknownAge} شكوى (لا تملك تاريخ استلام أو إنشاء صالحاً).";
                                AgingUnknownAgeBanner.Visibility = Visibility.Visible;
                            }
                            else
                            {
                                AgingUnknownAgeLabel.Text = string.Empty;
                                AgingUnknownAgeBanner.Visibility = Visibility.Collapsed;
                            }
                        }

                        if (PendingRepliesSummaryLabel != null)
                        {
                            PendingRepliesSummaryLabel.Text =
                                $"مراسلات بانتظار الرد: {statistics.PendingReplyCorrespondencesCount} | تجاوزت الموعد المتوقع: {statistics.OverdueExpectedReplyCorrespondencesCount}";
                        }

                        if (OpenOverdueRepliesTextBlock != null)
                        {
                            OpenOverdueRepliesTextBlock.Text = statistics.OverdueExpectedReplyCorrespondencesCount > 0
                                ? $"المتأخرة ({statistics.OverdueExpectedReplyCorrespondencesCount})"
                                : "عرض المتأخرة";
                        }

                        if (SlaSummaryLabel != null)
                        {
                            SlaSummaryLabel.Text =
                                $"متأخرة عن SLA: {statistics.OverdueSlaCasesCount} | قريبة الانتهاء: {statistics.DueSoonSlaCasesCount}";
                        }

                        if (OpenOverdueSlaButtonText != null)
                        {
                            OpenOverdueSlaButtonText.Text = statistics.OverdueSlaCasesCount > 0
                                ? $"متأخرة SLA ({statistics.OverdueSlaCasesCount})"
                                : "المطلوب مني (SLA)";
                        }

                        // Update detailed information
                        if (AverageResolutionTimeLabel != null)
                        {
                            if (statistics.AverageResolutionTime > 0)
                            {
                                AverageResolutionTimeLabel.Text = $"{statistics.AverageResolutionTime:F1} يوم";
                            }
                            else
                            {
                                AverageResolutionTimeLabel.Text = "غير متوفر";
                            }
                        }

                        if (MostCommonCategoryLabel != null)
                        {
                            MostCommonCategoryLabel.Text = string.IsNullOrEmpty(statistics.MostCommonCategory) 
                                ? "غير متوفر" 
                                : statistics.MostCommonCategory;
                        }

                        if (MostActiveEmployeeLabel != null)
                        {
                            MostActiveEmployeeLabel.Text = string.IsNullOrEmpty(statistics.MostActiveEmployee) 
                                ? "غير متوفر" 
                                : statistics.MostActiveEmployee;
                        }

                        if (LastCaseDateLabel != null)
                        {
                            LastCaseDateLabel.Text = DateDisplayFormatter.FormatDate(statistics.LastCaseDate, "غير متوفر");
                        }

                        // Update progress bars
                        UpdateProgressBars(statistics);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Error updating UI elements: {ex.Message}");
                        _notificationService?.ShowError($"خطأ في تحديث واجهة المستخدم: {ex.Message}");
                    }
                });
                
                System.Diagnostics.Debug.WriteLine("LoadStatistics: Completed successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadStatistics error: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Stack trace: {ex.StackTrace}");
                _notificationService?.ShowError($"خطأ في تحميل الإحصائيات: {ex.Message}");
            }
        }

        private async Task LoadActiveCases()
        {
            try
            {
                // Query active cases directly in SQLite (Status != "تم حلها" && Status != "مغلقة")
                var activeCases = (await _caseService.GetActiveCasesAsync()).ToList();

                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        if (ActiveCasesDataGrid != null)
                        {
                            ActiveCasesDataGrid.ItemsSource = null;
                            ActiveCasesDataGrid.ItemsSource = activeCases;
                        }

                        if (ActiveCasesEmptyStatePanel != null)
                        {
                            ActiveCasesEmptyStatePanel.Visibility = activeCases.Count == 0
                                ? Visibility.Visible
                                : Visibility.Collapsed;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Error updating ActiveCasesDataGrid: {ex.Message}");
                        _notificationService?.ShowError($"خطأ في تحديث قائمة الشكاوى النشطة: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadActiveCases error: {ex.Message}");
                _notificationService?.ShowError($"خطأ في تحميل الشكاوى النشطة: {ex.Message}");
            }
        }

        private void UpdateProgressBars(CaseStatistics statistics)
        {
            if (statistics.TotalCases > 0)
            {
                NewCasesProgressBar.Value = (double)statistics.NewCases / statistics.TotalCases * 100;
                InProgressProgressBar.Value = (double)statistics.InProgressCases / statistics.TotalCases * 100;
                SolvedProgressBar.Value = (double)statistics.SolvedCases / statistics.TotalCases * 100;
                ClosedProgressBar.Value = (double)statistics.ClosedCases / statistics.TotalCases * 100;
            }
            else
            {
                NewCasesProgressBar.Value = 0;
                InProgressProgressBar.Value = 0;
                SolvedProgressBar.Value = 0;
                ClosedProgressBar.Value = 0;
            }

            if (statistics.ActiveCases > 0)
            {
                if (AgingUnderOneYearProgressBar != null)
                    AgingUnderOneYearProgressBar.Value = (double)statistics.ActiveCasesUnderOneYear / statistics.ActiveCases * 100;
                if (AgingOneToThreeYearsProgressBar != null)
                    AgingOneToThreeYearsProgressBar.Value = (double)statistics.ActiveCasesOneToThreeYears / statistics.ActiveCases * 100;
                if (AgingThreeToFiveYearsProgressBar != null)
                    AgingThreeToFiveYearsProgressBar.Value = (double)statistics.ActiveCasesThreeToFiveYears / statistics.ActiveCases * 100;
                if (AgingOverFiveYearsProgressBar != null)
                    AgingOverFiveYearsProgressBar.Value = (double)statistics.ActiveCasesOverFiveYears / statistics.ActiveCases * 100;
            }
            else
            {
                if (AgingUnderOneYearProgressBar != null) AgingUnderOneYearProgressBar.Value = 0;
                if (AgingOneToThreeYearsProgressBar != null) AgingOneToThreeYearsProgressBar.Value = 0;
                if (AgingThreeToFiveYearsProgressBar != null) AgingThreeToFiveYearsProgressBar.Value = 0;
                if (AgingOverFiveYearsProgressBar != null) AgingOverFiveYearsProgressBar.Value = 0;
            }
        }

        public async Task ReloadAfterDatabaseRestoreAsync()
        {
            await LoadStatistics();
            await LoadActiveCases();
            await LoadPendingCorrespondencesCountAsync();
            RefreshBackupHealthBanner();
        }

        private void RefreshBackupHealthBanner()
        {
            try
            {
                var backupService = _serviceProvider.GetService<IBackupService>();
                if (backupService == null || BackupHealthWarningBanner == null || BackupHealthWarningTextBlock == null)
                {
                    return;
                }

                var health = backupService.GetBackupHealthStatus();
                if (health.HasWarning && !string.IsNullOrWhiteSpace(health.WarningMessage))
                {
                    BackupHealthWarningTextBlock.Text = health.WarningMessage;
                    BackupHealthWarningBanner.Visibility = Visibility.Visible;
                    if (BackupWarningOpenSettingsButton != null)
                    {
                        var isAdmin = IsCurrentUserAdmin();
                        BackupWarningOpenSettingsButton.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
                        BackupWarningOpenSettingsButton.IsEnabled = isAdmin;
                    }
                }
                else
                {
                    BackupHealthWarningBanner.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                // Best-effort health banner check
            }
        }

        public async Task RefreshAfterCategoryChangesAsync()
        {
            await LoadStatistics();
            await LoadActiveCases();
        }

        private async Task LoadPendingCorrespondencesCountAsync()
        {
            try
            {
                var pending = await _correspondenceService.GetPendingReplyCorrespondencesAsync();
                int count = pending?.Count ?? 0;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (OpenPendingCorrespondencesTextBlock != null)
                    {
                        OpenPendingCorrespondencesTextBlock.Text = count > 0
                            ? $"مراسلات بانتظار الرد ({count})"
                            : "مراسلات بانتظار الرد";
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadPendingCorrespondencesCountAsync error: {ex.Message}");
            }
        }

        private void OpenMainWindowWithOptionalSearchResults(
            List<Case>? searchResults = null,
            int? selectedCaseId = null,
            MainWindowInitialFilter? initialFilter = null)
        {
            var app = System.Windows.Application.Current;
            var openedMainWindow = false;
            try
            {
                if (app != null)
                {
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }

                var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
                if (searchResults != null)
                {
                    mainWindow.SetInitialSearchResults(searchResults, selectedCaseId);
                }
                else if (initialFilter != null)
                {
                    mainWindow.SetInitialFilter(initialFilter);
                }
                mainWindow.Show();
                openedMainWindow = true;
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة الشكاوى: {ex.Message}", NotificationType.Error);
            }
            finally
            {
                if (app != null)
                {
                    app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                }
            }

            if (openedMainWindow)
            {
                _forceClosing = true;
                this.Close();
            }
        }

        private void OpenCasesManagement_Click(object sender, RoutedEventArgs e)
        {
            OpenMainWindowWithOptionalSearchResults();
        }

        private void DrillDownTotalCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults();

        private void DrillDownNewCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { StatusFilter = CaseStatuses.New });

        private void DrillDownInProgressCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { StatusFilter = CaseStatuses.InProgress });

        private void DrillDownSolvedCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { StatusFilter = CaseStatuses.Solved });

        private void DrillDownClosedCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { StatusFilter = CaseStatuses.Closed });

        private void DrillDownActiveCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { ActiveOnly = true });

        private void DrillDownThisMonthCases_Click(object sender, RoutedEventArgs e)
        {
            var today = DateTime.Today;
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter
            {
                YearFilter = today.Year,
                MonthFilter = today.Month
            });
        }

        private void DrillDownThisYearCases_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { YearFilter = DateTime.Today.Year });

        private void DrillDownAgingUnder1Year_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { AgingBucketFilter = CaseAgingHelper.UnderOneYear });

        private void DrillDownAging1To3Years_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { AgingBucketFilter = CaseAgingHelper.OneToThreeYears });

        private void DrillDownAging3To5Years_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { AgingBucketFilter = CaseAgingHelper.ThreeToFiveYears });

        private void DrillDownAgingOver5Years_Click(object sender, RoutedEventArgs e) =>
            OpenMainWindowWithOptionalSearchResults(initialFilter: new MainWindowInitialFilter { AgingBucketFilter = CaseAgingHelper.OverFiveYears });

        private async void OpenCustomers_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var customersWindow = _serviceProvider.GetRequiredService<CustomersWindow>();
                customersWindow.Owner = this;
                customersWindow.ShowDialog();

                if (customersWindow.HasChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح سجل المشتركين: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenOverdueRepliesButton_Click(object sender, RoutedEventArgs e)
        {
            await OpenPendingCorrespondencesInternalAsync(startWithOverdueExpectedReply: true);
        }

        private async void OpenPendingCorrespondences_Click(object sender, RoutedEventArgs e)
        {
            await OpenPendingCorrespondencesInternalAsync(startWithOverdueExpectedReply: false);
        }

        private async void OpenMyWork_Click(object sender, RoutedEventArgs e)
        {
            await OpenMyWorkInternalAsync(startOnOverdueSla: false);
        }

        private async void OpenOverdueSlaButton_Click(object sender, RoutedEventArgs e)
        {
            await OpenMyWorkInternalAsync(startOnOverdueSla: true);
        }

        private async Task OpenMyWorkInternalAsync(bool startOnOverdueSla)
        {
            try
            {
                var myWorkWindow = _serviceProvider.GetRequiredService<MyWorkWindow>();
                if (startOnOverdueSla)
                {
                    myWorkWindow.StartOnOverdueSlaTab();
                }

                myWorkWindow.Owner = this;
                var dialogResult = myWorkWindow.ShowDialog();

                if (dialogResult == true && myWorkWindow.SelectedCaseIdToOpen is int targetCaseId && targetCaseId > 0)
                {
                    await OpenCaseDetailFromDashboardAsync(
                        targetCaseId,
                        myWorkWindow.SelectedCorrespondenceIdToOpen);
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"تعذر فتح نافذة «المطلوب مني»: {ex.Message}", NotificationType.Error);
            }
        }

        private async Task OpenPendingCorrespondencesInternalAsync(bool startWithOverdueExpectedReply)
        {
            try
            {
                var pendingWindow = _serviceProvider.GetRequiredService<PendingCorrespondencesWindow>();
                if (startWithOverdueExpectedReply)
                {
                    pendingWindow.StartWithOverdueExpectedReplyFilter();
                }

                pendingWindow.Owner = this;
                var dialogResult = pendingWindow.ShowDialog();

                if (pendingWindow.HasChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                }
                else
                {
                    await LoadPendingCorrespondencesCountAsync();
                }

                if (dialogResult == true && pendingWindow.SelectedCorrespondenceToOpen != null)
                {
                    await OpenCaseDetailFromDashboardAsync(
                        pendingWindow.SelectedCorrespondenceToOpen.CaseId,
                        pendingWindow.SelectedCorrespondenceToOpen.CorrespondenceId);
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح نافذة المراسلات بانتظار الرد: {ex.Message}", NotificationType.Error);
            }
        }

        private void ActiveCasesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selected = ActiveCasesDataGrid?.SelectedItem as Case;

            if (OpenActiveCaseSubscriberProfileButton != null)
            {
                bool hasSubscriber = selected != null &&
                                     !string.IsNullOrWhiteSpace(selected.SubscriberNumber);
                OpenActiveCaseSubscriberProfileButton.IsEnabled = hasSubscriber;
                OpenActiveCaseSubscriberProfileButton.ToolTip = hasSubscriber
                    ? "عرض ملف المشترك وتاريخ جميع شكاواه"
                    : "اختر شكوى تحتوي على رقم مشترك لعرض ملف المشترك وسجل شكاواه";
            }

            if (ExportSelectedCasePdfMenuItem != null)
            {
                bool hasCase = selected != null;
                ExportSelectedCasePdfMenuItem.IsEnabled = hasCase;
                ExportSelectedCasePdfMenuItem.ToolTip = hasCase
                    ? "تصدير تقرير الشكوى المحددة في الجدول بصيغة PDF"
                    : "اختر شكوى من جدول الشكاوى النشطة أولاً لتصدير تقريرها PDF";
            }
        }

        private async void OpenActiveCaseSubscriberProfile_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveCasesDataGrid?.SelectedItem is not Case selected ||
                string.IsNullOrWhiteSpace(selected.SubscriberNumber))
            {
                return;
            }

            try
            {
                var profileWindow = _serviceProvider.GetRequiredService<SubscriberProfileWindow>();
                profileWindow.Owner = this;
                if (selected.CustomerId.HasValue && selected.CustomerId.Value > 0)
                {
                    profileWindow.InitializeForCustomerId(selected.CustomerId.Value, selected.SubscriberNumber);
                }
                else
                {
                    profileWindow.InitializeForSubscriberNumber(selected.SubscriberNumber);
                }

                profileWindow.ShowDialog();
                if (profileWindow.HasChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح ملف المشترك: {ex.Message}", NotificationType.Error);
            }
        }

        private async void ExportAgingExcelButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                List<Case> activeCases;
                using (BusyScope.Enter(ExportAgingExcelMenuItem))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                    activeCases = (await _caseService.GetActiveCasesAsync()).ToList();
                }

                if (stats == null)
                {
                    WpfMessageBox.Show(
                        "بيانات الإحصائيات غير جاهزة حالياً. يرجى الضغط على تحديث والمحاولة مرة أخرى.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "تصدير تقرير عمر الشكاوى النشطة (Excel)",
                    Filter = "ملف Excel (*.xlsx)|*.xlsx",
                    DefaultExt = ".xlsx",
                    AddExtension = true,
                    FileName = $"cases_aging_report_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = saveFileDialog.FileName;
                if (!string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    filePath += ".xlsx";
                }

                var progressDialog = new ExportProgressDialog(
                    "تصدير تقرير عمر الشكاوى النشطة",
                    (progress, token) => _caseExportService.ExportAgingReportToExcelAsync(stats, activeCases, filePath, progress, token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService?.ShowNotification("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف.", NotificationType.Warning);
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    WpfMessageBox.Show(
                        $"تعذر تصدير تقرير عمر الشكاوى:\n{progressDialog.ExportException.Message}",
                        "خطأ في التصدير",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService?.ShowNotification($"تم تصدير تقرير عمر الشكاوى ({activeCases.Count} شكوى نشطة) بنجاح", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر تصدير تقرير عمر الشكاوى:\n{ex.Message}",
                    "خطأ في التصدير",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

    }
}
