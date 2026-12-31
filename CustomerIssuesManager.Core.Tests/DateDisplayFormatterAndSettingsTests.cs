using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests
{
    public class DateDisplayFormatterAndSettingsTests
    {
        [Fact]
        public void FormatDate_ValidDate_ReturnsCanonicalYyyyMmDd()
        {
            var dt = new DateTime(2026, 12, 25, 17, 45, 9);

            Assert.Equal("2026/12/25", DateDisplayFormatter.FormatDate(dt));
            Assert.Equal("2026/12/25", DateDisplayFormatter.FormatDate((DateTime?)dt));
        }

        [Fact]
        public void FormatDateTime_ValidDateTime_ReturnsCanonicalYyyyMmDdHhMm()
        {
            var dt = new DateTime(2026, 3, 7, 9, 5, 42);

            Assert.Equal("2026/03/07 09:05", DateDisplayFormatter.FormatDateTime(dt));
            Assert.Equal("2026/03/07 09:05", DateDisplayFormatter.FormatDateTime((DateTime?)dt));
            Assert.Equal("2026/03/07 09:05:42", DateDisplayFormatter.FormatDateTimeWithSeconds(dt));
            Assert.Equal("2026/03/07 09:05:42", DateDisplayFormatter.FormatDateTimeWithSeconds((DateTime?)dt));
        }

        [Fact]
        public void Formatters_NullOrMinValueOrYearOne_NeverOutput0001()
        {
            DateTime? nullDate = null;
            var yearOne = new DateTime(1, 6, 15, 10, 30, 0);

            Assert.Equal(string.Empty, DateDisplayFormatter.FormatDate(nullDate));
            Assert.Equal(string.Empty, DateDisplayFormatter.FormatDate(DateTime.MinValue));
            Assert.Equal(string.Empty, DateDisplayFormatter.FormatDate(yearOne));
            Assert.Equal("غير متوفر", DateDisplayFormatter.FormatDate(DateTime.MinValue, "غير متوفر"));
            Assert.Equal("غير محدد", DateDisplayFormatter.FormatDateTime(nullDate, "غير محدد"));
            Assert.Equal("غير محدد", DateDisplayFormatter.FormatDateTime(yearOne, "غير محدد"));
            Assert.Equal(string.Empty, DateDisplayFormatter.FormatDateTimeWithSeconds(DateTime.MinValue));

            Assert.DoesNotContain("0001", DateDisplayFormatter.FormatDate(DateTime.MinValue));
            Assert.DoesNotContain("0001", DateDisplayFormatter.FormatDateTime(yearOne));
        }

        [Fact]
        public void Formatters_UnderArabicRegionalCulture_RemainGregorianAndInvariant()
        {
            var originalCulture = Thread.CurrentThread.CurrentCulture;
            var originalUiCulture = Thread.CurrentThread.CurrentUICulture;

            try
            {
                var arabicSaudi = new CultureInfo("ar-SA");
                Thread.CurrentThread.CurrentCulture = arabicSaudi;
                Thread.CurrentThread.CurrentUICulture = arabicSaudi;

                var dt = new DateTime(2026, 11, 5, 14, 8, 3);

                Assert.Equal("2026/11/05", DateDisplayFormatter.FormatDate(dt));
                Assert.Equal("2026/11/05 14:08", DateDisplayFormatter.FormatDateTime(dt));
                Assert.Equal("2026/11/05 14:08:03", DateDisplayFormatter.FormatDateTimeWithSeconds(dt));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = originalCulture;
                Thread.CurrentThread.CurrentUICulture = originalUiCulture;
            }
        }

        [Fact]
        public async Task SettingsService_LegacyJsonWithDarkMode_DeserializesCleanlyOnStartupAndImport()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "CIM_SettingsTests_" + Guid.NewGuid().ToString("N"));
            var appBase = Path.Combine(tempDir, "App");
            var localAppData = Path.Combine(tempDir, "LocalAppData");
            Directory.CreateDirectory(appBase);
            Directory.CreateDirectory(localAppData);

            using var pathScope = CustomerIssuesManager.Core.Data.DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);
            var settingsPath = CustomerIssuesManager.Core.Data.DatabasePathResolver.SettingsFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);

            try
            {
                const string legacyJson = """
                {
                  "AttachmentManagementMode": "MoveToFolder",
                  "CustomAttachmentsFolder": "C:\\Attachments",
                  "OrganizeByDate": false,
                  "DarkMode": true,
                  "ShowNotifications": false,
                  "Language": "ar",
                  "AutoBackup": true,
                  "BackupCount": 15,
                  "BackupRetention": 45,
                  "DatabasePath": "C:\\Data\\CustomerIssues.db"
                }
                """;

                // 1. Verify startup constructor loads a legacy settings.json file containing removed "DarkMode"
                File.WriteAllText(settingsPath, legacyJson);
                var startupService = new SettingsService();
                Assert.False(startupService.GetShowNotifications());
                Assert.Equal("MoveToFolder", startupService.GetAttachmentManagementMode());
                Assert.Equal(15, startupService.GetBackupCount());
                Assert.Equal(45, startupService.GetBackupRetention());

                // 2. Verify JSON import also tolerates legacy "DarkMode" field cleanly
                bool loaded = await startupService.LoadSettingsFromJsonAsync(legacyJson);
                Assert.True(loaded);
                Assert.Equal("MoveToFolder", startupService.GetAttachmentManagementMode());
                Assert.Equal(15, startupService.GetBackupCount());
                Assert.Equal(45, startupService.GetBackupRetention());
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SettingsService_ResetToDefaults_EnforcesAdminRbacAndPreservesActiveDatabasePath()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "CIM_SettingsTests_" + Guid.NewGuid().ToString("N"));
            var appBase = Path.Combine(tempDir, "App");
            var localAppData = Path.Combine(tempDir, "LocalAppData");
            Directory.CreateDirectory(appBase);
            Directory.CreateDirectory(localAppData);

            using var pathScope = CustomerIssuesManager.Core.Data.DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);

            try
            {
                var session = new CurrentUserSession();
                var service = new SettingsService(session);

                // Unauthenticated & Employee sessions are rejected
                Assert.Throws<UnauthorizedAccessException>(() => service.ResetToDefaults());

                session.SetCurrentUser(new Employee
                {
                    Id = 2,
                    Name = "موظف",
                    PerformanceNumber = "E2",
                    IsActive = true,
                    Role = EmployeeRoles.Employee
                });
                Assert.Throws<UnauthorizedAccessException>(() => service.ResetToDefaults());

                // Admin customizes settings including a custom DatabasePath
                session.SetCurrentUser(new Employee
                {
                    Id = 1,
                    Name = "مدير النظام",
                    PerformanceNumber = "A1",
                    IsActive = true,
                    Role = EmployeeRoles.Admin
                });

                const string activeDbPath = @"C:\CustomData\CustomerIssues.db";
                service.SetDatabasePath(activeDbPath);
                service.SetAttachmentManagementMode("MoveToFolder");
                service.SetOrganizeByDate(false);
                service.SetShowNotifications(false);
                service.SetAutoBackup(false);
                service.SetBackupCount(42);
                service.SetBackupRetention(99);

                // ResetToDefaults restores user-configurable defaults without corrupting active DatabasePath
                service.ResetToDefaults();

                Assert.Equal(SettingsService.DefaultAttachmentMode, service.GetAttachmentManagementMode());
                Assert.Equal(string.Empty, service.GetCustomAttachmentsFolder());
                Assert.True(service.GetOrganizeByDate());
                Assert.True(service.GetShowNotifications());
                Assert.True(service.GetAutoBackup());
                Assert.Equal(10, service.GetBackupCount());
                Assert.Equal(30, service.GetBackupRetention());
                Assert.Equal(SettingsService.DefaultWeeklyBackupRetentionWeeks, service.GetWeeklyBackupRetentionWeeks());
                Assert.Equal(activeDbPath, service.GetDatabasePath());
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
