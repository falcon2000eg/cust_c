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
}
