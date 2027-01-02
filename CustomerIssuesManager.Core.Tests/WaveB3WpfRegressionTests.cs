using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

[Collection(RealAppDiValidationCollection.Name)]
public class WaveB3WpfRegressionTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string ReadRepoFile(string relativePath)
    {
        return File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath));
    }

    [Fact]
    public void DashboardWindow_UpdateProgressBars_ResetsInProgressWhenTotalCasesZero_Aud034()
    {
        var source = ReadRepoFile("CustomerIssuesManager/DashboardWindow.xaml.cs");
        var match = Regex.Match(
            source,
            @"private void UpdateProgressBars\(CaseStatistics statistics\)(?<body>.*?)if \(statistics\.ActiveCases > 0\)",
            RegexOptions.Singleline);

        Assert.True(match.Success, "Could not locate UpdateProgressBars.");
        var body = match.Groups["body"].Value;
        var elseIdx = body.IndexOf("else", StringComparison.Ordinal);
        Assert.True(elseIdx >= 0, "Expected else branch in UpdateProgressBars.");
        var elseBlock = body[elseIdx..];

        Assert.Contains("NewCasesProgressBar.Value = 0;", elseBlock);
        Assert.Contains("InProgressProgressBar.Value = 0;", elseBlock);
        Assert.Contains("SolvedProgressBar.Value = 0;", elseBlock);
        Assert.Contains("ClosedProgressBar.Value = 0;", elseBlock);
    }

    [Fact]
    public void MoveAttachmentDialog_GuardsFindParentAndDoubleClick_Aud039()
    {
        var source = ReadRepoFile("CustomerIssuesManager/MoveAttachmentDialog.xaml.cs");
        Assert.Contains("current is Visual || current is System.Windows.Media.Media3D.Visual3D", source);
        Assert.Contains("LogicalTreeHelper.GetParent(current)", source);
        var dblClickIdx = source.IndexOf("private async void TargetCasesDataGrid_MouseDoubleClick", StringComparison.Ordinal);
        Assert.True(dblClickIdx >= 0);
        var dblClickBody = source.Substring(dblClickIdx, Math.Min(600, source.Length - dblClickIdx));
        Assert.Contains("try", dblClickBody);
        Assert.Contains("catch (Exception", dblClickBody);
    }

    [Fact]
    public void CaseDetailAndMainWindow_SaveTab6BeforeClosingAndNavigateDisplayedItems_Aud030()
    {
        var detailSource = ReadRepoFile("CustomerIssuesManager/CaseDetailWindow.xaml.cs");
        var detailSaveIdx = detailSource.IndexOf("private async void SaveButton_Click(", StringComparison.Ordinal);
        Assert.True(detailSaveIdx >= 0);
        var detailSaveBody = detailSource.Substring(detailSaveIdx, Math.Min(1200, detailSource.Length - detailSaveIdx));
        var trySaveIdx = detailSaveBody.IndexOf("TechnicalDetailsPanel.TrySavePendingChangesAsync()", StringComparison.Ordinal);
        var bypassIdx = detailSaveBody.IndexOf("_bypassCloseGuard = true;", StringComparison.Ordinal);
        Assert.True(trySaveIdx >= 0 && bypassIdx > trySaveIdx, "Tab 6 must be saved before _bypassCloseGuard = true.");

        var mainSource = ReadRepoFile("CustomerIssuesManager/MainWindow.xaml.cs");
        Assert.Contains("SaveFromButtonOrShortcutAsync()", mainSource);
        Assert.Contains("GetCurrentlyDisplayedCaseItems()", mainSource);
        var prevIdx = mainSource.IndexOf("private async Task NavigateToPreviousCaseAsync()", StringComparison.Ordinal);
        var nextIdx = mainSource.IndexOf("private async Task NavigateToNextCaseAsync()", StringComparison.Ordinal);
        Assert.True(prevIdx >= 0 && nextIdx > prevIdx);
        var prevBody = mainSource.Substring(prevIdx, nextIdx - prevIdx);
        Assert.DoesNotContain("_listFilterViewModel.AllCaseItems", prevBody);
        Assert.Contains("GetCurrentlyDisplayedCaseItems()", prevBody);
    }

    [Fact]
    public void CaseDetailWindow_RefreshCategoriesAsync_GuardsIsLoadingAndAuditDoubleClick_Aud032()
    {
        var source = ReadRepoFile("CustomerIssuesManager/CaseDetailWindow.xaml.cs");
        var refreshIdx = source.IndexOf("public async Task RefreshCategoriesAsync()", StringComparison.Ordinal);
        Assert.True(refreshIdx >= 0);
        var refreshBody = source.Substring(refreshIdx, Math.Min(1600, source.Length - refreshIdx));
        Assert.Contains("bool prevLoading = _isLoading;", refreshBody);
        Assert.Contains("_isLoading = true;", refreshBody);
        Assert.Contains("_isLoading = prevLoading;", refreshBody);

        var dblClickIdx = source.IndexOf("private void AuditLogDataGrid_MouseDoubleClick(", StringComparison.Ordinal);
        Assert.True(dblClickIdx >= 0);
        var dblClickBody = source.Substring(dblClickIdx, Math.Min(350, source.Length - dblClickIdx));
        Assert.Contains("FindParent<DataGridRow>", dblClickBody);
    }

    [Fact]
    public void TechnicalAndTimelinePanels_PassOriginalStoredValueAndExposeDirtyState_Aud031()
    {
        Assert.Contains("originalStoredValue: _editingAction?.ActionDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml.cs"));
        Assert.Contains("public bool HasUnsavedChanges =>", ReadRepoFile("CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml.cs"));
        Assert.Contains("originalStoredValue: _editingFault?.FaultStartDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml.cs"));
        Assert.Contains("originalStoredValue: _editingFault?.MeterReturnDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml.cs"));
        Assert.Contains("originalStoredValue: _loadedRecord?.ErrorStartDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml.cs"));
        Assert.Contains("originalStoredValue: _loadedRecord?.CorrectReadingDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml.cs"));
        Assert.Contains("originalStoredValue: originalStoredValue", ReadRepoFile("CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml.cs"));
        Assert.Contains("_loadedRecord?.TransferDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml.cs"));
        Assert.Contains("originalStoredValue: _loadedRecord?.DetectedDate", ReadRepoFile("CustomerIssuesManager/Controls/CaseTamperingPanel.xaml.cs"));
        Assert.Contains("CaseActionsPanel?.HasUnsavedChanges", ReadRepoFile("CustomerIssuesManager/MainWindow.xaml.cs"));
        Assert.Contains("CaseActionsPanel?.HasUnsavedChanges", ReadRepoFile("CustomerIssuesManager/CaseDetailWindow.xaml.cs"));
    }

    [Fact]
    public void MainWindow_PopulatesAndClearsRelatedCasesOnSelection_Aud028()
    {
        var source = ReadRepoFile("CustomerIssuesManager/MainWindow.xaml.cs");
        Assert.Contains("private async Task LoadRelatedCasesOnlyAsync(Case caseData, int expectedSelectionVersion)", source);
        Assert.Contains("_ = LoadRelatedCasesOnlyAsync(freshCase, selectionVersion);", source);
        Assert.Contains("_ = LoadRelatedCasesOnlyAsync(updatedCase, _selectCaseVersion);", source);
        Assert.Contains("else if (RelatedCasesPanel != null)", source);
        Assert.Contains("RelatedCasesPanel.Clear();", source);
    }

    [Fact]
    public void MainWindowAndCaseDetail_ProtectAsyncVoidHandlersAndUnsubscribeTimer_Aud029()
    {
        var mainSource = ReadRepoFile("CustomerIssuesManager/MainWindow.xaml.cs");
        Assert.Contains("_timer.Tick -= Timer_Tick;", mainSource);
        Assert.Contains("خطأ في تحديث إجراءات الشكوى", mainSource);
        Assert.Contains("خطأ في تحديث البيانات الفنية", mainSource);
        Assert.Contains("خطأ في فتح المراسلة", mainSource);
        Assert.Contains("خطأ في تحديث البيانات", mainSource);

        var detailSource = ReadRepoFile("CustomerIssuesManager/CaseDetailWindow.xaml.cs");
        Assert.Contains("CaseDetailWindow.ActionsChanged error", detailSource);
        Assert.Contains("CaseDetailWindow.TechnicalDetailsChanged error", detailSource);
    }

    [Fact]
    public void App_GuardsSwitchUserForcedLogoutShutdownModeAndRestoreReentrancy_Aud027()
    {
        var source = ReadRepoFile("CustomerIssuesManager/App.xaml.cs");
        Assert.Contains("_isRestoreFlowActive", source);
        Assert.Contains("case CaseDetailWindow detailWindow:", source);
        Assert.Contains("detailWindow.PrepareForForceCloseForRestore();", source);
        Assert.Contains("HasActiveImportOrExportWindow()", source);
        Assert.Contains("dirtyDetailWindows", source);
        Assert.Contains("if (switchedShutdownMode)", source);
        Assert.Contains("this.ShutdownMode = ShutdownMode.OnLastWindowClose;", source);
    }

    [Fact]
    public void SettingsWindow_KeepsDefaultAttachmentsBlankAndRollsBackOnValidationFailure_Aud033()
    {
        var source = ReadRepoFile("CustomerIssuesManager/SettingsWindow.xaml.cs");
        var loadIdx = source.IndexOf("private void LoadCurrentSettings()", StringComparison.Ordinal);
        Assert.True(loadIdx >= 0);
        var loadSnippet = source.Substring(loadIdx, Math.Min(900, source.Length - loadIdx));
        Assert.Contains("? string.Empty", loadSnippet);
        Assert.DoesNotContain("? _fileManagerService.GetManagedAttachmentsBasePath()", loadSnippet);

        var resetIdx = source.IndexOf("private void ResetAttachmentsFolder_Click(", StringComparison.Ordinal);
        Assert.True(resetIdx >= 0);
        var resetSnippet = source.Substring(resetIdx, Math.Min(450, source.Length - resetIdx));
        Assert.Contains("CustomAttachmentsFolderTextBox.Text = string.Empty;", resetSnippet);

        Assert.Contains("prevCustomAttachments", source);
        Assert.Contains("أخطاء في الإعدادات (لم يتم حفظ التعديلات)", source);
    }

    [Fact]
    public void AllCasesFlexibleReportAndExcelImport_HandleChildChangesSessionDemotionAndCts_Aud035()
    {
        var allCases = ReadRepoFile("CustomerIssuesManager/AllCasesWindow.xaml.cs");
        Assert.Contains("detailWindow.ShowDialog() == true || detailWindow.HasChildChanges", allCases);
        Assert.Contains("_currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;", allCases);
        Assert.Contains("_currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;", allCases);

        var flex = ReadRepoFile("CustomerIssuesManager/FlexibleReportBuilderWindow.xaml.cs");
        Assert.Contains("bool isCurrentPreview = ReferenceEquals(_previewCts, cts);", flex);
        Assert.Contains("FlexibleReportBuilderWindow.SessionChanged error", flex);

        var import = ReadRepoFile("CustomerIssuesManager/ExcelImportWindow.xaml.cs");
        var disposeIdx = import.IndexOf("// Release CTS before refreshing preview", StringComparison.Ordinal);
        var refreshIdx = import.IndexOf("await RunPreviewAsync(_currentPreview.SourceFilePath);", StringComparison.Ordinal);
        Assert.True(disposeIdx >= 0 && refreshIdx > disposeIdx);
    }

    [Fact]
    public void RecycleBinAdminWindowsAndSubscriberProfile_GuardBusyClosePreserveFilterAndValidatePhone_Aud036()
    {
        var recycle = ReadRepoFile("CustomerIssuesManager/RecycleBinWindow.xaml.cs");
        Assert.Contains("if (e.Key == Key.Escape && !_isBusy)", recycle);
        Assert.Contains("await LoadRecycleBinAsync(manageBusyFlag: false);", recycle);

        var cats = ReadRepoFile("CustomerIssuesManager/ManageCategoriesWindow.xaml.cs");
        Assert.Contains("_isActionInProgress = true;", cats);
        Assert.Contains("FindParent<DataGridRow>", cats);

        var emps = ReadRepoFile("CustomerIssuesManager/ManageEmployeesWindow.xaml.cs");
        Assert.Contains("ApplyEmployeesSearchFilter", emps);
        Assert.Contains("_pendingDemotionClose", emps);

        var lookups = ReadRepoFile("CustomerIssuesManager/ManageLookupsWindow.xaml.cs");
        Assert.Contains("_isLoadingTab", lookups);

        var profile = ReadRepoFile("CustomerIssuesManager/SubscriberProfileWindow.xaml.cs");
        Assert.Contains("ValidationHelper.ValidatePhoneNumber(EditPhoneTextBox, isRequired: false)", profile);
    }

    [Fact]
    public void App_PropagatesCategoryLookupAndEmployeeRefreshesAcrossOpenWindows_Aud037()
    {
        var app = ReadRepoFile("CustomerIssuesManager/App.xaml.cs");
        Assert.Contains("RefreshEmployeesAcrossOpenWindowsAsync()", app);
        Assert.Contains("case AllCasesWindow allCasesWindow:", app);
        Assert.Contains("case FlexibleReportBuilderWindow flexWindow:", app);
        Assert.Contains("case AuditLogWindow auditLogWindow:", app);

        Assert.Contains("public bool HasChanges { get; private set; }", ReadRepoFile("CustomerIssuesManager/ManageEmployeesWindow.xaml.cs"));
        Assert.Contains("public async Task RefreshCategoriesAsync()", ReadRepoFile("CustomerIssuesManager/AllCasesWindow.xaml.cs"));
        Assert.Contains("public async Task RefreshEmployeesAsync()", ReadRepoFile("CustomerIssuesManager/AllCasesWindow.xaml.cs"));
        Assert.Contains("public Task RefreshLookupsAsync()", ReadRepoFile("CustomerIssuesManager/FlexibleReportBuilderWindow.xaml.cs"));
        Assert.Contains("public async Task RefreshEmployeesAsync()", ReadRepoFile("CustomerIssuesManager/CaseDetailWindow.xaml.cs"));
        Assert.Contains("public Task RefreshEmployeesAsync()", ReadRepoFile("CustomerIssuesManager/AuditLogWindow.xaml.cs"));
    }

    [Fact]
    public void ExportIoErrorFormatter_DistinguishesMissingFileAndDirectoryFromLock_Aud038()
    {
        var missingFile = CustomerIssuesManager.Services.ExportIoErrorFormatter.Describe(
            new FileNotFoundException("missing.docx"), "ملف Word", "Microsoft Word");
        Assert.Contains("غير موجود", missingFile.Title);
        Assert.DoesNotContain("مفتوح حالياً", missingFile.Message);

        var missingDir = CustomerIssuesManager.Services.ExportIoErrorFormatter.Describe(
            new DirectoryNotFoundException("missing dir"), "ملف PDF", "Edge");
        Assert.Contains("المجلد", missingDir.Title);
        Assert.DoesNotContain("مفتوح حالياً", missingDir.Message);

        var locked = CustomerIssuesManager.Services.ExportIoErrorFormatter.Describe(
            new IOException("sharing violation"), "ملف PDF", "Edge");
        Assert.Contains("تعذر حفظ", locked.Title);
        Assert.Contains("مفتوح حالياً", locked.Message);

        var gen = ReadRepoFile("CustomerIssuesManager/GenerateWordLetterDialog.xaml.cs");
        Assert.Contains("GenerateWordLetterDialog_Closing", gen);
        Assert.Contains("FindParent<System.Windows.Controls.DataGridRow>", gen);
        Assert.Contains("ClipboardHelper.TrySetText", gen);
        Assert.Contains("ExportIoErrorFormatter.Describe", gen);
    }

    [Fact]
    public void DiagnosticWindow_UsesUnderscoreLogFilenameAndLightweightStatisticsCount()
    {
        var source = ReadRepoFile("CustomerIssuesManager/DiagnosticWindow.xaml.cs");
        Assert.Contains("app_{DateTime.Now:yyyy-MM-dd}.log", source);
        Assert.DoesNotContain("app-{DateTime.Now:yyyy-MM-dd}.log", source);
        Assert.Contains("caseService.GetCaseStatisticsAsync()", source);
        Assert.DoesNotContain("caseService.GetAllCasesAsync()", source);
    }

    [Fact]
    public void Adr01_NoColloquialOrBannedUserFacingStringsRemain_Aud006()
    {
        Assert.DoesNotContain("الحساب ده", ReadRepoFile("CustomerIssuesManager.Core/Services/IAuthService.cs"));
        Assert.Contains("إعادة تحميل", ReadRepoFile("CustomerIssuesManager.Core/Services/CaseConcurrencyConflictException.cs"));
        Assert.DoesNotContain("تحديث البيانات", ReadRepoFile("CustomerIssuesManager.Core/Services/CaseConcurrencyConflictException.cs"));
        Assert.DoesNotContain("الملف مش موجود", ReadRepoFile("CustomerIssuesManager.Core/Services/FileManagerService.cs"));
        Assert.DoesNotContain("قضية #", ReadRepoFile("CustomerIssuesManager.Core/Services/BackupService.cs"));
        Assert.DoesNotContain("رقم القضية", ReadRepoFile("CustomerIssuesManager.Core/Services/AuditLogDiffHelper.cs"));
        Assert.DoesNotContain("الحساب ده", ReadRepoFile("CustomerIssuesManager/LoginWindow.xaml.cs"));
        Assert.DoesNotContain("ده أول تسجيل", ReadRepoFile("CustomerIssuesManager/ChangePasswordDialog.xaml.cs"));
        Assert.DoesNotContain("حصل خطأ", ReadRepoFile("CustomerIssuesManager/AuditLogWindow.xaml.cs"));
        Assert.DoesNotContain("المراسلة دي", ReadRepoFile("CustomerIssuesManager/PendingCorrespondencesWindow.xaml.cs"));
        Assert.DoesNotContain("غير مرتبط بمشاكل", ReadRepoFile("CustomerIssuesManager/ManageCategoriesWindow.xaml.cs"));
        Assert.DoesNotContain("تقرير حالة العميل:", ReadRepoFile("CustomerIssuesManager/PrintPreviewWindow.xaml.cs"));
        Assert.DoesNotContain("مسجل قبل كده", ReadRepoFile("CustomerIssuesManager/SubscriberNumberInputHelper.cs"));
        Assert.DoesNotContain("مش جاهزة دلوقتي", ReadRepoFile("CustomerIssuesManager/DashboardWindow.xaml.cs"));
        Assert.DoesNotContain("لازم يكون", ReadRepoFile("CustomerIssuesManager/SettingsWindow.xaml.cs"));
        Assert.DoesNotContain("المرفق ده", ReadRepoFile("CustomerIssuesManager/AttachmentQuickActionHelper.cs"));
        Assert.DoesNotContain("المرفق ده", ReadRepoFile("CustomerIssuesManager/AttachmentDetailsWindow.xaml.cs"));
    }
}
