using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

[Collection(RealAppDiValidationCollection.Name)]
public sealed class WaveG2WpfTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dbPath;

    public WaveG2WpfTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CIM_WaveG2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _dbPath = Path.Combine(_tempRoot, "wave_g2.db");
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate CustomerIssuesManager.sln");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
        {
            throw new Xunit.Sdk.XunitException($"STA test failed: {captured}");
        }
    }

    private ServiceProvider BuildIsolatedServiceProvider()
    {
        File.WriteAllText(Path.Combine(_tempRoot, "portable.mode"), string.Empty);

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(options =>
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(_dbPath)));
        App.ConfigureServices(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using (var ctx = provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext())
        {
            ctx.Database.Migrate();
        }

        var session = provider.GetRequiredService<ICurrentUserSession>();
        session.SetCurrentUser(new Employee
        {
            Id = 1,
            Name = "مدير اختبار",
            PerformanceNumber = "1",
            Role = EmployeeRoles.Admin,
            IsActive = true
        });

        return provider;
    }

    private static byte[] CreateValidPngBytesOnSta()
    {
        byte[] bytes = Array.Empty<byte>();
        RunOnStaThread(() =>
        {
            var bmp = BitmapSource.Create(
                2, 2, 96, 96,
                PixelFormats.Bgra32,
                null,
                new byte[]
                {
                    255, 0, 0, 255, 0, 255, 0, 255,
                    0, 0, 255, 255, 255, 255, 255, 255
                },
                8);
            bytes = AttachmentImageHelper.EncodeBitmapSourceToPngBytes(bmp);
        });
        return bytes;
    }

    [Fact]
    public void CorrespondenceDialog_PaperOriginalDraftAndNullCaseIdGuard_WorkCleanlyOnSta()
    {
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);
        using var provider = BuildIsolatedServiceProvider();

        var caseService = provider.GetRequiredService<ICaseService>();
        var corrService = provider.GetRequiredService<ICorrespondenceService>();
        var employeeService = provider.GetRequiredService<IEmployeeService>();
        var fileManager = provider.GetRequiredService<IFileManagerService>();

        var sampleTiffPath = Path.Combine(_tempRoot, "scan_page.tif");
        File.WriteAllBytes(sampleTiffPath, new byte[] { 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00 });

        var pngBytes = CreateValidPngBytesOnSta();
        Assert.True(pngBytes.Length > 8);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, pngBytes.Take(4).ToArray());

        RunOnStaThread(() =>
        {
            var resources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. Null caseId disables attachment controls cleanly with Arabic tooltip
            var dialog = new CorrespondenceDialog(corrService, employeeService, resources);
            dialog.ConfigureAttachmentSupport(null, caseService, fileManager, currentUserId: 1);

            var attachBtn = Assert.IsType<System.Windows.Controls.Button>(dialog.FindName("AttachPaperFileButton"));
            var pasteBtn = Assert.IsType<System.Windows.Controls.Button>(dialog.FindName("PastePaperImageButton"));
            var linkBtn = Assert.IsType<System.Windows.Controls.Button>(dialog.FindName("LinkExistingAttachmentButton"));
            Assert.False(attachBtn.IsEnabled);
            Assert.False(pasteBtn.IsEnabled);
            Assert.False(linkBtn.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(attachBtn));
            Assert.False(string.IsNullOrWhiteSpace(attachBtn.ToolTip?.ToString()));

            // 2. Valid caseId enables all 3 buttons and keeps drafts strictly in memory
            dialog.ConfigureAttachmentSupport(42, caseService, fileManager, currentUserId: 1);
            Assert.True(attachBtn.IsEnabled);
            Assert.True(pasteBtn.IsEnabled);
            Assert.True(linkBtn.IsEnabled);
            Assert.False(dialog.HasPendingAttachmentChanges);

            Assert.True(dialog.AddPendingDiskFileForTest(sampleTiffPath));
            Assert.True(dialog.AddPendingPastedPngBytesForTest(pngBytes, "clipboard_p1.png"));
            Assert.True(dialog.HasPendingAttachmentChanges);
            Assert.Equal(2, dialog.PendingNewAttachments.Count);

            var diskDraft = dialog.PendingNewAttachments[0];
            Assert.False(diskDraft.IsPastedImage);
            Assert.Null(diskDraft.PastedPngBytes);
            Assert.Equal(Path.GetFullPath(sampleTiffPath), diskDraft.SourceFilePath);

            var pastedDraft = dialog.PendingNewAttachments[1];
            Assert.True(pastedDraft.IsPastedImage);
            Assert.NotNull(pastedDraft.PastedPngBytes);
            Assert.Equal(pngBytes.Length, pastedDraft.PastedPngBytes!.Length);

            var countText = Assert.IsType<TextBlock>(dialog.FindName("PaperOriginalCountTextBlock"));
            Assert.Equal("(2)", countText.Text);
            var itemsControl = Assert.IsType<ItemsControl>(dialog.FindName("PaperOriginalItemsControl"));
            Assert.Equal(Visibility.Visible, itemsControl.Visibility);

            // Clean close via internal field bypass? Simply verify preview temp cleanup works via WritePreviewStagingPng
            var tempPreview = CorrespondenceAttachmentSyncHelper.WritePreviewStagingPng(pngBytes);
            Assert.True(File.Exists(tempPreview));
            AttachmentImageHelper.TryDeleteStagingFile(tempPreview);
            Assert.False(File.Exists(tempPreview));
        });
    }

    [Fact]
    public async Task CorrespondenceAttachmentSyncHelper_AppliesDiskPastedLinkUnlink_AndIsolatesFailures()
    {
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);
        using var provider = BuildIsolatedServiceProvider();

        var caseService = provider.GetRequiredService<ICaseService>();
        var fileManager = provider.GetRequiredService<IFileManagerService>();
        var factory = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "مشترك تجربة G2",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Title = "شكوى اختبار الأصل الورقي",
            ProblemDescription = "اختبار ربط الصور وPDF بالمراسلات.",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Medium,
            CategoryId = 1,
            Category = null!,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var correspondence = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "خدمة العملاء",
            MessageContent = "خطاب اختباري",
            SentDate = DateTime.Today,
            CreatedById = 1
        }, modifierId: 1, authorEmployeeId: 1);

        var existingFilePath = Path.Combine(_tempRoot, "existing_doc.pdf");
        File.WriteAllBytes(existingFilePath, new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34 });
        var copiedExisting = await fileManager.CopyFileToCaseFolderAsync(existingFilePath, createdCase.Id);
        var existingAtt = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = Path.GetFileName(copiedExisting),
            FilePath = fileManager.ToStoredManagedPath(copiedExisting),
            FileType = fileManager.GetFileType(copiedExisting),
            FileSize = new FileInfo(copiedExisting).Length,
            UploadedById = 1
        }, actorId: 1, isCopiedToCaseFolder: true);

        var newDiskPdf = Path.Combine(_tempRoot, "paper_page1.pdf");
        File.WriteAllBytes(newDiskPdf, new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37 });
        var pngBytes = CreateValidPngBytesOnSta();

        // 1. Apply 1 link + 1 disk PDF + 1 pasted PNG
        var syncResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
            createdCase.Id,
            correspondence.Id,
            actorId: 1,
            unlinkAttachmentIds: Array.Empty<int>(),
            linkAttachmentIds: new[] { existingAtt.Id },
            newFiles: new[]
            {
                new PendingCorrespondenceAttachmentDraft
                {
                    SourceFilePath = newDiskPdf,
                    FileName = "paper_page1.pdf",
                    FileSize = new FileInfo(newDiskPdf).Length
                },
                new PendingCorrespondenceAttachmentDraft
                {
                    PastedPngBytes = pngBytes,
                    FileName = "pasted_page2.png",
                    FileSize = pngBytes.Length
                }
            },
            caseService,
            fileManager);

        Assert.False(syncResult.HasFailures);
        Assert.Equal(2, syncResult.AddedCount);
        Assert.Equal(1, syncResult.LinkedCount);

        var linkedAttachments = await caseService.GetCorrespondenceAttachmentsAsync(correspondence.Id);
        Assert.Equal(3, linkedAttachments.Count);

        // 2. Unlink existing attachment without deleting it from the complaint
        var unlinkResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
            createdCase.Id,
            correspondence.Id,
            actorId: 1,
            unlinkAttachmentIds: new[] { existingAtt.Id },
            linkAttachmentIds: Array.Empty<int>(),
            newFiles: Array.Empty<PendingCorrespondenceAttachmentDraft>(),
            caseService,
            fileManager);

        Assert.False(unlinkResult.HasFailures);
        Assert.Equal(1, unlinkResult.UnlinkedCount);
        Assert.Equal(2, (await caseService.GetCorrespondenceAttachmentsAsync(correspondence.Id)).Count);

        using (var ctx = factory.CreateDbContext())
        {
            var refreshedExisting = await ctx.Attachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == existingAtt.Id);
            Assert.NotNull(refreshedExisting);
            Assert.Null(refreshedExisting!.CorrespondenceId);
        }

        // 3. Failure isolation: invalid correspondence cleans up copied disk file (zero orphan files)
        var caseFolder = fileManager.GetCaseFolderPath(createdCase.Id);
        var filesBefore = Directory.GetFiles(caseFolder, "*", SearchOption.AllDirectories).Length;

        var failResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
            createdCase.Id,
            correspondenceId: 999999,
            actorId: 1,
            unlinkAttachmentIds: Array.Empty<int>(),
            linkAttachmentIds: Array.Empty<int>(),
            newFiles: new[]
            {
                new PendingCorrespondenceAttachmentDraft
                {
                    SourceFilePath = newDiskPdf,
                    FileName = "paper_should_cleanup.pdf",
                    FileSize = new FileInfo(newDiskPdf).Length
                }
            },
            caseService,
            fileManager);

        Assert.True(failResult.HasFailures);
        Assert.Equal(0, failResult.AddedCount);
        var filesAfter = Directory.GetFiles(caseFolder, "*", SearchOption.AllDirectories).Length;
        Assert.Equal(filesBefore, filesAfter);
    }

    [Fact]
    public void PanelsAndWindows_ExposeWaveG2PaperOriginalColumnsAndActions_OnSta()
    {
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);
        using var provider = BuildIsolatedServiceProvider();

        var caseService = provider.GetRequiredService<ICaseService>();
        var corrService = provider.GetRequiredService<ICorrespondenceService>();
        var employeeService = provider.GetRequiredService<IEmployeeService>();
        var fileManager = provider.GetRequiredService<IFileManagerService>();
        var session = provider.GetRequiredService<ICurrentUserSession>();

        RunOnStaThread(() =>
        {
            var resources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. CaseCorrespondencesPanel
            var corrPanel = new CaseCorrespondencesPanel(resources);
            var openPaperBtn = Assert.IsType<System.Windows.Controls.Button>(corrPanel.FindName("OpenPaperOriginalButton"));
            Assert.False(openPaperBtn.IsEnabled);
            var corrGrid = Assert.IsType<DataGrid>(corrPanel.FindName("CorrespondencesDataGrid"));
            Assert.Contains(corrGrid.Columns, c => string.Equals(c.Header?.ToString(), "الأصل الورقي", StringComparison.Ordinal));

            var sampleCorr = new Correspondence
            {
                Id = 1,
                YearlySequenceNumber = "2027-0001",
                MessageContent = "مراسلة بمرفق",
                Attachments = new List<Attachment>
                {
                    new() { Id = 10, FileName = "p1.pdf", FilePath = "Case_1/p1.pdf", FileSize = 1024 }
                }
            };
            corrPanel.BindCorrespondences(new[] { sampleCorr }, "فارغ", string.Empty);
            corrGrid.SelectedItem = sampleCorr;
            Assert.True(openPaperBtn.IsEnabled);

            // 2. CaseAttachmentsPanel
            var attPanel = new CaseAttachmentsPanel(resources);
            var attGrid = Assert.IsType<DataGrid>(attPanel.FindName("AttachmentsDataGrid"));
            Assert.Contains(attGrid.Columns, c => string.Equals(c.Header?.ToString(), "المراسلة المرتبطة", StringComparison.Ordinal));
            Assert.NotNull(attPanel.FindName("LinkToCorrespondenceMenuItem"));
            Assert.NotNull(attPanel.FindName("UnlinkFromCorrespondenceMenuItem"));

            // 3. CaseDetailWindow
            var detailWindow = new CaseDetailWindow(
                caseService,
                employeeService,
                fileManager,
                resources,
                caseToEdit: null,
                currentUserSession: session,
                caseActionService: provider.GetService<ICaseActionService>(),
                lookupManagementService: provider.GetService<ILookupManagementService>());
            Assert.NotNull(detailWindow.FindName("OpenPaperOriginalButton"));
            var detailCorrGrid = Assert.IsType<DataGrid>(detailWindow.FindName("CorrespondencesDataGrid"));
            Assert.Contains(detailCorrGrid.Columns, c => string.Equals(c.Header?.ToString(), "الأصل الورقي", StringComparison.Ordinal));
            var detailAttGrid = Assert.IsType<DataGrid>(detailWindow.FindName("AttachmentsDataGrid"));
            Assert.Contains(detailAttGrid.Columns, c => string.Equals(c.Header?.ToString(), "المراسلة المرتبطة", StringComparison.Ordinal));
            Assert.NotNull(detailWindow.FindName("LinkToCorrespondenceMenuItem"));
            Assert.NotNull(detailWindow.FindName("UnlinkFromCorrespondenceMenuItem"));
            detailWindow.Close();

            // 4. PendingCorrespondencesWindow (null-safe IFileManagerService test with minimal provider)
            var minimalServices = new ServiceCollection().BuildServiceProvider();
            var pendingWindow = new PendingCorrespondencesWindow(caseService, corrService, employeeService, minimalServices, resources);
            var pendingOpenPaperBtn = Assert.IsType<System.Windows.Controls.Button>(pendingWindow.FindName("OpenPaperOriginalButton"));
            Assert.False(pendingOpenPaperBtn.IsEnabled);
            var pendingGrid = Assert.IsType<DataGrid>(pendingWindow.FindName("PendingDataGrid"));
            Assert.Contains(pendingGrid.Columns, c => string.Equals(c.Header?.ToString(), "الأصل الورقي", StringComparison.Ordinal));
            pendingWindow.Close();
        });
    }

    [Fact]
    public void MainWindowAndDashboardWindow_NavigationAndExitParity_ZeroDuplicatesAndNoRed()
    {
        var uiDir = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        // 1. MainWindow.xaml checks
        var mainDoc = XDocument.Load(Path.Combine(uiDir, "MainWindow.xaml"));
        var headerExitBtn = mainDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Button" && (string?)e.Attribute(x + "Name") == "ExitButton");
        Assert.Null(headerExitBtn);

        var backBtn = mainDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Button" && (string?)e.Attribute(x + "Name") == "BackToDashboardButton");
        Assert.NotNull(backBtn);
        Assert.Equal("BackToDashboard_Click", (string?)backBtn!.Attribute("Click"));

        var exitMenuItems = mainDoc.Descendants()
            .Where(e => e.Name.LocalName == "MenuItem" && (string?)e.Attribute("Click") == "Exit_Click")
            .ToList();
        Assert.Single(exitMenuItems);
        Assert.Equal("ExitMenuItem", (string?)exitMenuItems[0].Attribute(x + "Name"));
        Assert.DoesNotContain("Danger", (string?)exitMenuItems[0].Attribute("Foreground") ?? string.Empty, StringComparison.Ordinal);

        var mainMoreParent = exitMenuItems[0].Parent!;
        Assert.Equal("ExitMenuItem", (string?)mainMoreParent.Elements().Last().Attribute(x + "Name"));
        Assert.Equal("Separator", mainMoreParent.Elements().Reverse().Skip(1).First().Name.LocalName);

        var backMenuDupes = mainDoc.Descendants()
            .Where(e => e.Name.LocalName == "MenuItem" && (string?)e.Attribute("Click") == "BackToDashboard_Click")
            .ToList();
        Assert.Empty(backMenuDupes);

        // 2. DashboardWindow.xaml checks (Option B: neutral Exit at bottom of More menu)
        var dashDoc = XDocument.Load(Path.Combine(uiDir, "DashboardWindow.xaml"));
        var dashExitItems = dashDoc.Descendants()
            .Where(e => e.Name.LocalName == "MenuItem" && (string?)e.Attribute("Click") == "Exit_Click")
            .ToList();
        Assert.Single(dashExitItems);
        Assert.Equal("DashboardExitMenuItem", (string?)dashExitItems[0].Attribute(x + "Name"));
        Assert.DoesNotContain("Danger", (string?)dashExitItems[0].Attribute("Foreground") ?? string.Empty, StringComparison.Ordinal);

        var dashMoreParent = dashExitItems[0].Parent!;
        Assert.Equal("DashboardExitMenuItem", (string?)dashMoreParent.Elements().Last().Attribute(x + "Name"));
        Assert.Equal("Separator", dashMoreParent.Elements().Reverse().Skip(1).First().Name.LocalName);

        // 3. Real STA instantiation checks
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);
        using var provider = BuildIsolatedServiceProvider();
        RunOnStaThread(() =>
        {
            var resources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            var mainWindow = new MainWindow(
                provider.GetRequiredService<ICaseService>(),
                provider,
                provider.GetRequiredService<CaseListFilterViewModel>(),
                provider.GetRequiredService<CaseEditorViewModel>(),
                provider.GetRequiredService<CaseAttachmentsViewModel>(),
                provider.GetRequiredService<CaseCorrespondencesViewModel>(),
                provider.GetRequiredService<CaseExportPrintCoordinator>(),
                resources);
            Assert.Null(mainWindow.FindName("ExitButton"));
            Assert.NotNull(mainWindow.FindName("BackToDashboardButton"));
            Assert.NotNull(mainWindow.FindName("ExitMenuItem"));
            mainWindow.PrepareForForceCloseWithoutShutdown();
            mainWindow.Close();

            var dashboard = new DashboardWindow(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<ICaseStatisticsService>(),
                provider.GetRequiredService<ICaseExportService>(),
                provider.GetRequiredService<ICorrespondenceService>(),
                provider.GetRequiredService<IPdfReportService>(),
                provider.GetRequiredService<IWordExportService>(),
                provider.GetRequiredService<IPrintService>(),
                provider,
                resources);
            Assert.NotNull(dashboard.FindName("DashboardExitMenuItem"));
            dashboard.PrepareForForceCloseWithoutShutdown();
            dashboard.Close();
        });
    }
}
