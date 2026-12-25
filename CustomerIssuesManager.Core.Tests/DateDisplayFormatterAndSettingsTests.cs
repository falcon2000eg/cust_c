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
        public async Task SettingsService_LegacyJsonWithDarkMode_DeserializesCleanly()
        {
            var settingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
            string? backupContent = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;

            try
            {
                var service = new SettingsService();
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

                bool loaded = await service.LoadSettingsFromJsonAsync(legacyJson);

                Assert.True(loaded);
                Assert.True(service.GetDarkMode());
                Assert.False(service.GetShowNotifications());
                Assert.Equal("MoveToFolder", service.GetAttachmentManagementMode());
                Assert.Equal(15, service.GetBackupCount());
                Assert.Equal(45, service.GetBackupRetention());
            }
            finally
            {
                if (backupContent != null)
                {
                    File.WriteAllText(settingsPath, backupContent);
                }
                else if (File.Exists(settingsPath))
                {
                    File.Delete(settingsPath);
                }
            }
        }
    }
}
