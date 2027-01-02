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
        {
            try
            {
                InitializeComponent();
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
                    ? $"👤 {user.Name}"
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

                        if (OpenOverdueRepliesButton != null)
                        {
                            OpenOverdueRepliesButton.Content = statistics.OverdueExpectedReplyCorrespondencesCount > 0
                                ? $"⏳ المتأخرة ({statistics.OverdueExpectedReplyCorrespondencesCount})"
                                : "⏳ عرض المتأخرة";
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
                    if (OpenPendingCorrespondencesButton != null)
                    {
                        OpenPendingCorrespondencesButton.Content = count > 0
                            ? $"⏳ مراسلات بانتظار الرد ({count})"
                            : "⏳ مراسلات بانتظار الرد";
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
            if (OpenActiveCaseSubscriberProfileButton == null)
            {
                return;
            }

            bool hasSubscriber = ActiveCasesDataGrid?.SelectedItem is Case selected &&
                                 !string.IsNullOrWhiteSpace(selected.SubscriberNumber);
            OpenActiveCaseSubscriberProfileButton.IsEnabled = hasSubscriber;
            OpenActiveCaseSubscriberProfileButton.ToolTip = hasSubscriber
                ? "عرض ملف المشترك وتاريخ جميع شكاواه"
                : "اختر شكوى تحتوي على رقم مشترك لعرض ملف المشترك وسجل شكاواه";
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
                using (BusyScope.Enter(ExportAgingExcelButton))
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
                    "📊 تصدير تقرير عمر الشكاوى النشطة",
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

        private async void OpenAdvancedSearch_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var advancedSearchWindow = _serviceProvider.GetRequiredService<AdvancedSearchWindow>();
                advancedSearchWindow.Owner = this;
                if (advancedSearchWindow.ShowDialog() != true)
                {
                    return;
                }

                if (advancedSearchWindow.SelectedCase != null)
                {
                    await OpenCaseDetailFromDashboardAsync(advancedSearchWindow.SelectedCase.Id);
                    return;
                }

                if (advancedSearchWindow.SearchResults.Count > 0)
                {
                    OpenMainWindowWithOptionalSearchResults(advancedSearchWindow.SearchResults);
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح البحث المتقدم: {ex.Message}", NotificationType.Error);
            }
        }

        private async Task OpenCaseDetailFromDashboardAsync(int caseId, int? focusCorrespondenceId = null)
        {
            if (_isOpeningCase)
            {
                return;
            }

            _isOpeningCase = true;
            try
            {
                Case? fullCase;
                using (BusyScope.Enter())
                {
                    fullCase = await _caseService.GetCaseByIdAsync(caseId);
                }

                if (fullCase == null)
                {
                    WpfMessageBox.Show(
                        "هذه الشكوى غير موجودة حالياً في قاعدة البيانات، قد تكون حُذفت.",
                        "الشكوى غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                    return;
                }

                var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                var fileManagerService = _serviceProvider.GetRequiredService<IFileManagerService>();
                var settingsService = _serviceProvider.GetService<ISettingsService>();
                var lookupService = _serviceProvider.GetService<ILookupManagementService>();
                var meterFaultService = _serviceProvider.GetService<ICaseMeterFaultService>();
                var technicalDetailsService = _serviceProvider.GetService<ICaseTechnicalDetailsService>();
                var detailWindow = new CaseDetailWindow(
                    _caseService,
                    employeeService,
                    fileManagerService,
                    fullCase,
                    settingsService,
                    lookupManagementService: lookupService,
                    meterFaultService: meterFaultService,
                    technicalDetailsService: technicalDetailsService)
                {
                    Owner = this
                };

                if (focusCorrespondenceId.HasValue)
                {
                    detailWindow.FocusCorrespondenceOnLoad(focusCorrespondenceId.Value);
                }

                var saved = detailWindow.ShowDialog() == true;
                if (saved || detailWindow.HasChildChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                    _notificationService?.ShowNotification("تم تحديث بيانات لوحة التحكم بعد تعديل الشكوى", NotificationType.Success);
                }
            }
            finally
            {
                _isOpeningCase = false;
            }
        }

        private async void OpenEmployeeManagement_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var employeeManagementWindow = _serviceProvider.GetRequiredService<ManageEmployeesWindow>();
                employeeManagementWindow.Owner = this;
                employeeManagementWindow.ShowDialog();
                if (employeeManagementWindow.HasChanges && System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.RefreshEmployeesAcrossOpenWindowsAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة الموظفين: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenCategoriesManagement_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var categoriesWindow = _serviceProvider.GetRequiredService<ManageCategoriesWindow>();
                categoriesWindow.Owner = this;
                categoriesWindow.ShowDialog();

                if (categoriesWindow.HasChanges)
                {
                    if (System.Windows.Application.Current is App currentApp)
                    {
                        await currentApp.RefreshCategoriesAcrossOpenWindowsAsync();
                    }
                    else
                    {
                        await RefreshAfterCategoryChangesAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة التصنيفات: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenLookupsManagement_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var lookupsWindow = _serviceProvider.GetRequiredService<ManageLookupsWindow>();
                lookupsWindow.Owner = this;
                lookupsWindow.ShowDialog();

                if (lookupsWindow.HasChanges && System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.RefreshLookupsAcrossOpenWindowsAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة القوائم المرجعية: {ex.Message}", NotificationType.Error);
            }
        }

        private void OpenAuditLog_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var auditLogWindow = _serviceProvider.GetRequiredService<AuditLogWindow>();
                auditLogWindow.Owner = this;
                auditLogWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح سجل التدقيق العام: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenRecycleBin_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var recycleBinWindow = _serviceProvider.GetRequiredService<RecycleBinWindow>();
                recycleBinWindow.Owner = this;
                recycleBinWindow.ShowDialog();

                if (recycleBinWindow.HasChanges)
                {
                    await ReloadAfterDatabaseRestoreAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح سلة المحذوفات: {ex.Message}", NotificationType.Error);
            }
        }

        private void OpenMonthlyReport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var reportDialog = _serviceProvider.GetRequiredService<MonthlyReportDialog>();
                reportDialog.Owner = this;
                reportDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open MonthlyReportDialog from DashboardWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService?.ShowError(
                    "فشل في فتح نافذة التقرير الإداري الشهري",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private void OpenFlexibleReportBuilder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var builderWindow = _serviceProvider.GetRequiredService<FlexibleReportBuilderWindow>();
                builderWindow.Owner = this;
                builderWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open FlexibleReportBuilderWindow from DashboardWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService?.ShowError(
                    "فشل في فتح منشئ تقارير Excel المرنة",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private async void OpenExcelImport_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var importWindow = _serviceProvider.GetRequiredService<ExcelImportWindow>();
                importWindow.Owner = this;
                importWindow.ShowDialog();

                if (importWindow.HasImportedCases)
                {
                    await ReloadAfterDatabaseRestoreAsync();
                }
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open ExcelImportWindow from DashboardWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService?.ShowError("فشل في فتح نافذة الاستيراد من Excel", detail, "تأكد من صلاحيات المدير وحاول مرة أخرى");
            }
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var settingsWindow = _serviceProvider.GetRequiredService<SettingsWindow>();
                settingsWindow.Owner = this;
                settingsWindow.ShowDialog();
                RefreshBackupHealthBanner();
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            var currentUser = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            if (currentUser == null)
            {
                return;
            }

            try
            {
                var authService = _serviceProvider.GetRequiredService<IAuthService>();
                var passwordHasher = _serviceProvider.GetRequiredService<IPasswordHasher>();
                var dialog = new ChangePasswordDialog(
                    authService,
                    passwordHasher,
                    currentUser.Id,
                    currentUser.Name,
                    ChangePasswordMode.SelfChange)
                {
                    Owner = this
                };

                if (dialog.ShowDialog() == true)
                {
                    if (dialog.UpdatedEmployee != null)
                    {
                        App.SetCurrentUser(dialog.UpdatedEmployee);
                    }
                    _notificationService?.ShowNotification("تم تغيير كلمة المرور بنجاح", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر تغيير كلمة المرور:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void SwitchUser_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.SwitchUserAsync();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر تبديل المستخدم:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RefreshStatistics_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (BusyScope.Enter(RefreshButton))
                {
                    await LoadStatistics();
                    await LoadActiveCases();
                    await LoadPendingCorrespondencesCountAsync();
                    RefreshBackupHealthBanner();
                }
                _notificationService?.ShowNotification("تم تحديث البيانات بنجاح", NotificationType.Success);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"حدث خطأ أثناء تحديث البيانات: {ex.Message}", NotificationType.Error);
            }
        }

        private static string EnsurePdfExtension(string filePath)
        {
            return string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase)
                ? filePath
                : filePath + ".pdf";
        }

        private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
        {
            var current = child;
            while (current != null)
            {
                if (current is T target)
                {
                    return target;
                }

                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return null;
        }

        private async void ActiveCasesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_isOpeningCase)
            {
                return;
            }

            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (ActiveCasesDataGrid?.SelectedItem is not Case selectedCase)
            {
                return;
            }

            _isOpeningCase = true;
            try
            {
                Case? fullCase;
                using (BusyScope.Enter())
                {
                    fullCase = await _caseService.GetCaseByIdAsync(selectedCase.Id);
                }

                if (fullCase == null)
                {
                    WpfMessageBox.Show(
                        "هذه الشكوى غير موجودة حالياً في قاعدة البيانات، قد تكون حُذفت.",
                        "الشكوى غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                    }
                    return;
                }

                var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                var fileManagerService = _serviceProvider.GetRequiredService<IFileManagerService>();
                var settingsService = _serviceProvider.GetService<ISettingsService>();
                var lookupService = _serviceProvider.GetService<ILookupManagementService>();
                var meterFaultService = _serviceProvider.GetService<ICaseMeterFaultService>();
                var technicalDetailsService = _serviceProvider.GetService<ICaseTechnicalDetailsService>();
                var detailWindow = new CaseDetailWindow(
                    _caseService,
                    employeeService,
                    fileManagerService,
                    fullCase,
                    settingsService,
                    lookupManagementService: lookupService,
                    meterFaultService: meterFaultService,
                    technicalDetailsService: technicalDetailsService)
                {
                    Owner = this
                };

                var saved = detailWindow.ShowDialog() == true;
                if (saved || detailWindow.HasChildChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                    _notificationService?.ShowNotification("تم تحديث بيانات لوحة التحكم بعد تعديل الشكوى", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء فتح تفاصيل الشكوى:\n{ex.Message}",
                    "خطأ في فتح الشكوى",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isOpeningCase = false;
            }
        }

        private async Task<CaseStatistics?> EnsureStatisticsLoadedAsync()
        {
            if (_latestStatistics != null)
            {
                return _latestStatistics;
            }

            using (BusyScope.Enter())
            {
                var stats = await _caseStatisticsService.GetCaseStatisticsAsync();
                if (stats != null)
                {
                    _latestStatistics = stats;
                }

                return _latestStatistics;
            }
        }

        private async void PrintStatistics_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                using (BusyScope.Enter(PrintStatisticsButton))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                }
                if (stats == null)
                {
                    WpfMessageBox.Show(
                        "بيانات الإحصائيات مش جاهزة دلوقتي. برجاء الضغط على تحديث والمحاولة مرة تانية.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var previewWindow = new PrintPreviewWindow(_printService, stats, "تقرير إحصائيات لوحة التحكم")
                {
                    Owner = this
                };
                previewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح معاينة طباعة الإحصائيات:\n{ex.Message}",
                    "خطأ في الطباعة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void ExportManagementSummaryWord_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                List<Case> allCases;
                using (BusyScope.Enter(ExportManagementSummaryWordButton))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                    allCases = (await _caseService.GetAllCasesAsync()).ToList();
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ الملخص الإداري للشكاوى بصيغة Word",
                    Filter = "مستند Word (*.docx)|*.docx",
                    DefaultExt = ".docx",
                    AddExtension = true,
                    FileName = $"ملخص_إداري_لوحة_التحكم_{DateTime.Now:yyyyMMdd_HHmmss}.docx"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = saveFileDialog.FileName;
                if (!string.Equals(Path.GetExtension(filePath), ".docx", StringComparison.OrdinalIgnoreCase))
                {
                    filePath += ".docx";
                }

                var progressDialog = new ExportProgressDialog(
                    "تصدير الملخص الإداري بصيغة Word",
                    (progress, token) => _wordExportService.ExportManagementSummaryToWordAsync(
                        allCases,
                        filePath,
                        reportTitle: "الملخص الإداري العام للشكاوى",
                        filterSummary: "جميع الشكاوى المسجلة في النظام",
                        statistics: stats,
                        progress: progress,
                        cancellationToken: token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService?.ShowWarning("تم إلغاء تصدير الملخص الإداري ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService?.ShowError(
                            "تعذر حفظ ملف Word",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word). يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService?.ShowFileError("تصدير الملخص الإداري بصيغة Word", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير الملخص الإداري العام ({allCases.Count} شكوى) بصيغة Word",
                        newValues: new
                        {
                            ExportType = "WordManagementSummary",
                            RowCount = allCases.Count,
                            Scope = "لوحة التحكم",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);

                    _notificationService?.ShowSuccess(
                        "تم تصدير الملخص الإداري Word بنجاح",
                        $"تم حفظ الملخص الإداري في:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير الملخص الإداري بصيغة Word", ex);
            }
        }

        private async void ExportKpiExcel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<Case> allCases;
                using (BusyScope.Enter(ExportKpiExcelButton))
                {
                    allCases = (await _caseService.GetAllCasesAsync()).ToList();
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "تصدير مصنف Excel بالمؤشرات وتفاصيل الشكاوى",
                    Filter = "ملف Excel (*.xlsx)|*.xlsx",
                    DefaultExt = ".xlsx",
                    AddExtension = true,
                    FileName = $"تقرير_الشكاوى_والمؤشرات_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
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
                    "تصدير مصنف Excel (ملخص المؤشرات والتفاصيل)",
                    (progress, token) => _caseExportService.ExportCasesWorkbookWithKpiAsync(
                        allCases,
                        filePath,
                        reportTitle: "ملخص مؤشرات الشكاوى العام",
                        filterSummary: "جميع الشكاوى المسجلة في النظام",
                        progress: progress,
                        cancellationToken: token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService?.ShowWarning("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService?.ShowError(
                            "تعذر حفظ ملف Excel",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Excel). يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService?.ShowFileError("تصدير مصنف Excel", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService?.ShowSuccess(
                        "تم تصدير مصنف Excel بنجاح",
                        $"تم تصدير {allCases.Count} شكوى مع ملخص المؤشرات إلى:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير مصنف Excel", ex);
            }
        }

        private async void ExportStatisticsPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                using (BusyScope.Enter(ExportStatisticsPdfButton))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                }
                if (stats == null)
                {
                    WpfMessageBox.Show(
                        "بيانات الإحصائيات مش جاهزة دلوقتي. برجاء الضغط على تحديث والمحاولة مرة تانية.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير إحصائيات لوحة التحكم بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_إحصائيات_لوحة_التحكم_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportStatisticsPdfButton))
                {
                    await _pdfReportService.GenerateStatisticsReportAsync(
                        stats,
                        filePath,
                        reportTitle: "تقرير إحصائيات لوحة التحكم");
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: "تم تصدير تقرير إحصائيات لوحة التحكم بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = stats.TotalCases,
                            Scope = "إحصائيات لوحة التحكم",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير الإحصائيات PDF بنجاح",
                    $"تم حفظ التقرير في:\n{filePath}");
            }
            catch (IOException)
            {
                _notificationService?.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير الإحصائيات بصيغة PDF", ex);
            }
        }

        private async void ExportSelectedCasePdf_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveCasesDataGrid?.SelectedItem is not Case selectedCase)
            {
                _notificationService?.ShowWarning("يرجى اختيار شكوى من جدول الشكاوى النشطة أولاً لتصديرها بصيغة PDF");
                return;
            }

            try
            {
                Case fullCase;
                using (BusyScope.Enter(ExportSelectedCasePdfButton))
                {
                    fullCase = await _caseService.GetCaseByIdAsync(selectedCase.Id) ?? selectedCase;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير الشكوى بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_شكوى_{fullCase.Id}_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportSelectedCasePdfButton))
                {
                    await _pdfReportService.GenerateSingleCaseReportAsync(fullCase, filePath);
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = 1,
                            Scope = $"شكوى واحدة ({CaseNumberHelper.GetDisplayNumber(fullCase)})",
                            FileName = Path.GetFileName(filePath)
                        },
                        caseId: fullCase.Id,
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير PDF بنجاح",
                    $"تم حفظ تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} في:\n{filePath}");
            }
            catch (IOException)
            {
                _notificationService?.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، يرجى إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير الشكوى بصيغة PDF", ex);
            }
        }

        private async void ExportActiveCasesPdf_Click(object sender, RoutedEventArgs e)
        {
            // Snapshot exact displayed rows synchronously on the UI thread
            var displayedCases = ActiveCasesDataGrid?.Items.OfType<Case>().ToList() ?? new List<Case>();
            if (displayedCases.Count == 0)
            {
                _notificationService?.ShowWarning("لا توجد شكاوى نشطة معروضة حالياً لتصديرها إلى PDF");
                return;
            }

            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ تقرير الشكاوى النشطة بصيغة PDF",
                Filter = "ملف PDF (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                AddExtension = true,
                FileName = $"تقرير_الشكاوى_النشطة_{DateTime.Now:yyyyMMdd_HHmmss}"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = EnsurePdfExtension(saveFileDialog.FileName);
            try
            {
                using (BusyScope.Enter(ExportActiveCasesPdfButton))
                {
                    await _pdfReportService.GenerateFilteredCasesSummaryReportAsync(
                        displayedCases,
                        filePath,
                        reportTitle: "تقرير ملخص الشكاوى النشطة",
                        filterSummary: "الشكاوى النشطة (غير محلولة وغير مغلقة)");
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير تقرير الشكاوى النشطة ({displayedCases.Count} شكوى) بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = displayedCases.Count,
                            Scope = "الشكاوى النشطة",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير PDF بنجاح",
                    $"تم تصدير {displayedCases.Count} شكوى إلى:\n{filePath}");
            }
            catch (IOException)
            {
                _notificationService?.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، يرجى إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير الشكاوى النشطة بصيغة PDF", ex);
            }
        }

        private async void ExportCorrespondencesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<Correspondence> correspondences;
                using (BusyScope.Enter(ExportCorrespondencesPdfButton))
                {
                    correspondences = (await _correspondenceService.GetAllCorrespondencesAsync()).ToList();
                }

                if (correspondences.Count == 0)
                {
                    _notificationService?.ShowWarning("لا توجد مراسلات مسجلة في النظام لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير المراسلات بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_المراسلات_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportCorrespondencesPdfButton))
                {
                    await _pdfReportService.GenerateCorrespondenceReportAsync(
                        correspondences,
                        filePath,
                        reportTitle: "تقرير جميع المراسلات");
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير تقرير جميع المراسلات ({correspondences.Count} مراسلة) بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = correspondences.Count,
                            Scope = "جميع المراسلات",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير المراسلات بنجاح",
                    $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
            }
            catch (IOException)
            {
                _notificationService?.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير المراسلات بصيغة PDF", ex);
            }
        }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            var helpMessage = @"دليل استخدام النظام:

1. إدارة الشكاوى: عرض وإدارة جميع شكاوى العملاء
2. البحث المتقدم: البحث في الشكاوى بمعايير متعددة
3. إدارة الموظفين: إضافة وتعديل وحذف الموظفين
4. الإعدادات: تكوين النظام والنسخ الاحتياطي

للحصول على مساعدة إضافية، يرجى التواصل مع مدير النظام.";

            WpfMessageBox.Show(helpMessage, "دليل الاستخدام", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var currentYear = DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);
            var version = AppVersionHelper.GetDisplayVersion();
            var aboutMessage = $@"نظام إدارة شكاوى العملاء
الإصدار: {version}
المطور: مصطفى اسماعيل
التاريخ: {currentYear}

هذا النظام مصمم لإدارة شكاوى العملاء وتتبعها بكفاءة.";

            WpfMessageBox.Show(aboutMessage, "حول النظام", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}