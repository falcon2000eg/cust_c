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
}
