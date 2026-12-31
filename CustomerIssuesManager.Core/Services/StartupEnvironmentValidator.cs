using CustomerIssuesManager.Core.Data;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CustomerIssuesManager.Core.Services;

public sealed class StartupEnvironmentIssue
{
    public string Area { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsMissingExplicitPath { get; init; }
}

public sealed class StartupEnvironmentCheckResult
{
    public bool IsSuccess => Issues.Count == 0;
    public List<StartupEnvironmentIssue> Issues { get; init; } = new();
    public bool HasMissingExplicitDatabasePath { get; init; }
    public bool HasReadOnlyOrPermissionError { get; init; }
    public string FormattedArabicMessage { get; init; } = string.Empty;
}

/// <summary>
/// فاحص صلاحيات الكتابة وسلامة مسارات التشغيل قبل فتح SQLite أو تنفيذ أي ترحيلات.
/// </summary>
public static class StartupEnvironmentValidator
{
    private static readonly byte[] ProbePayload = Encoding.UTF8.GetBytes("probe");

    public static StartupEnvironmentCheckResult Validate(
        string? baseDirectory,
        string? configuredDatabasePath = null,
        string? configuredAttachmentsFolder = null,
        string? configuredBackupsDirectory = null)
    {
        var issues = new List<StartupEnvironmentIssue>();
        var probedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasMissingExplicitDb = false;
        bool hasReadOnlyOrPermission = false;

        var resolvedBaseDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? DatabasePathResolver.DataRootPath
            : baseDirectory.Trim();

        try
        {
            resolvedBaseDir = Path.GetFullPath(resolvedBaseDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new StartupEnvironmentIssue
            {
                Area = "مجلد البيانات",
                TargetPath = resolvedBaseDir,
                Description = $"مسار مجلد البيانات غير صالح: {ex.Message}"
            });
            return BuildResult(issues, hasMissingExplicitDb: false, hasReadOnlyOrPermission: true);
        }

        // 1. Probe active data root directory (DataRootPath in Standard Mode, AppBaseDirectory in Portable Mode)
        if (!TryProbeDirectoryWriteAccess(resolvedBaseDir, out var baseError))
        {
            hasReadOnlyOrPermission = true;
            issues.Add(new StartupEnvironmentIssue
            {
                Area = "مجلد البيانات",
                TargetPath = resolvedBaseDir,
                Description = $"لا توجد صلاحية كتابة داخل مجلد البيانات ({baseError})."
            });
        }
        probedDirectories.Add(resolvedBaseDir);

        // 2. Check configured database path & file writability
        var defaultDbPath = DatabasePathResolver.GetDefaultDatabasePath(resolvedBaseDir);
        string resolvedDbPath;
        try
        {
            resolvedDbPath = DatabasePathResolver.ResolveDatabasePath(configuredDatabasePath, resolvedBaseDir);
        }
        catch (Exception ex)
        {
            hasReadOnlyOrPermission = true;
            issues.Add(new StartupEnvironmentIssue
            {
                Area = "قاعدة البيانات",
                TargetPath = configuredDatabasePath ?? string.Empty,
                Description = $"مسار قاعدة البيانات المسجّل في الإعدادات غير صالح: {ex.Message}"
            });
            return BuildResult(issues, hasMissingExplicitDb, hasReadOnlyOrPermission);
        }

        var isExplicitCustomDbPath = !string.IsNullOrWhiteSpace(configuredDatabasePath) &&
            !string.Equals(resolvedDbPath, defaultDbPath, StringComparison.OrdinalIgnoreCase);

        if (isExplicitCustomDbPath && !File.Exists(resolvedDbPath))
        {
            hasMissingExplicitDb = true;
            issues.Add(new StartupEnvironmentIssue
            {
                Area = "قاعدة البيانات",
                TargetPath = resolvedDbPath,
                Description = "ملف قاعدة البيانات المخصص المسجّل في الإعدادات غير موجود في هذا المسار.",
                IsMissingExplicitPath = true
            });
        }

        var dbDirectory = Path.GetDirectoryName(resolvedDbPath);
        if (!string.IsNullOrWhiteSpace(dbDirectory))
        {
            if (Directory.Exists(dbDirectory))
            {
                if (probedDirectories.Add(dbDirectory) && !TryProbeDirectoryWriteAccess(dbDirectory, out var dbDirError))
                {
                    hasReadOnlyOrPermission = true;
                    issues.Add(new StartupEnvironmentIssue
                    {
                        Area = "مجلد قاعدة البيانات",
                        TargetPath = dbDirectory,
                        Description = $"مجلد قاعدة البيانات للقراءة فقط أو لا توجد عليه صلاحية كتابة ({dbDirError})."
                    });
                }
            }
            else if (!isExplicitCustomDbPath)
            {
                var nearestAncestor = FindNearestExistingDirectory(dbDirectory);
                if (string.IsNullOrWhiteSpace(nearestAncestor))
                {
                    hasReadOnlyOrPermission = true;
                    issues.Add(new StartupEnvironmentIssue
                    {
                        Area = "مجلد قاعدة البيانات",
                        TargetPath = dbDirectory,
                        Description = "تعذر الوصول إلى القرص أو المجلد الأب الخاص بقاعدة البيانات."
                    });
                }
                else if (probedDirectories.Add(nearestAncestor) && !TryProbeDirectoryWriteAccess(nearestAncestor, out var ancError))
                {
                    hasReadOnlyOrPermission = true;
                    issues.Add(new StartupEnvironmentIssue
                    {
                        Area = "مجلد قاعدة البيانات",
                        TargetPath = nearestAncestor,
                        Description = $"لا توجد صلاحية إنشاء مجلد قاعدة البيانات ({ancError})."
                    });
                }
            }
        }

        if (File.Exists(resolvedDbPath))
        {
            if (!TryProbeFileReadWriteAccess(resolvedDbPath, out var dbFileError))
            {
                hasReadOnlyOrPermission = true;
                issues.Add(new StartupEnvironmentIssue
                {
                    Area = "ملف قاعدة البيانات",
                    TargetPath = resolvedDbPath,
                    Description = $"ملف قاعدة البيانات للقراءة فقط أو غير قابل للكتابة ({dbFileError})."
                });
            }
        }

        // 3. Check managed Attachments directory
        ProbeOptionalDataDirectory(
            areaName: "مجلد المرفقات",
            resolvedPath: DatabasePathResolver.ResolveAttachmentsDirectory(configuredAttachmentsFolder, resolvedBaseDir),
            probedDirectories,
            issues,
            ref hasReadOnlyOrPermission);

        // 4. Check Backups directory
        ProbeOptionalDataDirectory(
            areaName: "مجلد النسخ الاحتياطي",
            resolvedPath: DatabasePathResolver.ResolveBackupsDirectory(configuredBackupsDirectory, resolvedBaseDir),
            probedDirectories,
            issues,
            ref hasReadOnlyOrPermission);

        // 5. Check Logs directory
        ProbeOptionalDataDirectory(
            areaName: "مجلد السجلات",
            resolvedPath: DatabasePathResolver.GetLogsDirectory(resolvedBaseDir),
            probedDirectories,
            issues,
            ref hasReadOnlyOrPermission);

        return BuildResult(issues, hasMissingExplicitDb, hasReadOnlyOrPermission);
    }

    private static void ProbeOptionalDataDirectory(
        string areaName,
        string resolvedPath,
        HashSet<string> probedDirectories,
        List<StartupEnvironmentIssue> issues,
        ref bool hasReadOnlyOrPermission)
    {
        if (File.Exists(resolvedPath))
        {
            hasReadOnlyOrPermission = true;
            issues.Add(new StartupEnvironmentIssue
            {
                Area = areaName,
                TargetPath = resolvedPath,
                Description = $"يوجد ملف عادي بنفس مسار {areaName} مما يمنع إنشاء المجلد."
            });
            return;
        }

        if (Directory.Exists(resolvedPath))
        {
            if (probedDirectories.Add(resolvedPath) && !TryProbeDirectoryWriteAccess(resolvedPath, out var dirError))
            {
                hasReadOnlyOrPermission = true;
                issues.Add(new StartupEnvironmentIssue
                {
                    Area = areaName,
                    TargetPath = resolvedPath,
                    Description = $"{areaName} للقراءة فقط أو لا توجد عليه صلاحية كتابة ({dirError})."
                });
            }
            return;
        }

        var nearestAncestor = FindNearestExistingDirectory(resolvedPath);
        if (string.IsNullOrWhiteSpace(nearestAncestor))
        {
            hasReadOnlyOrPermission = true;
            issues.Add(new StartupEnvironmentIssue
            {
                Area = areaName,
                TargetPath = resolvedPath,
                Description = $"القرص أو المسار الخاص بـ {areaName} غير متاح حالياً."
            });
            return;
        }

        if (probedDirectories.Add(nearestAncestor) && !TryProbeDirectoryWriteAccess(nearestAncestor, out var ancestorError))
        {
            hasReadOnlyOrPermission = true;
            issues.Add(new StartupEnvironmentIssue
            {
                Area = areaName,
                TargetPath = nearestAncestor,
                Description = $"لا توجد صلاحية إنشاء {areaName} داخل المسار ({ancestorError})."
            });
        }
    }

    public static bool TryProbeDirectoryWriteAccess(string directoryPath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            errorMessage = "المجلد غير موجود";
            return false;
        }

        var probePath = Path.Combine(directoryPath, $".write_probe_{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 128,
                FileOptions.WriteThrough))
            {
                stream.Write(ProbePayload, 0, ProbePayload.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Delete(probePath);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            errorMessage = "صلاحيات الكتابة غير متوفرة";
            return false;
        }
        catch (IOException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        finally
        {
            if (File.Exists(probePath))
            {
                try
                {
                    File.Delete(probePath);
                }
                catch
                {
                    // Best-effort cleanup
                }
            }
        }
    }

    public static bool TryProbeFileReadWriteAccess(string filePath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            var attrs = File.GetAttributes(filePath);
            if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
            {
                errorMessage = "الملف محدد للقراءة فقط (Read-Only)";
                return false;
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            return stream.CanWrite;
        }
        catch (UnauthorizedAccessException)
        {
            errorMessage = "صلاحيات التعديل على الملف غير متوفرة";
            return false;
        }
        catch (IOException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static string? FindNearestExistingDirectory(string path)
    {
        try
        {
            var current = Path.GetFullPath(path);
            while (!string.IsNullOrWhiteSpace(current))
            {
                if (Directory.Exists(current))
                {
                    return current;
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent;
            }
        }
        catch
        {
            // Ignore invalid path formats
        }

        return null;
    }

    private static StartupEnvironmentCheckResult BuildResult(
        List<StartupEnvironmentIssue> issues,
        bool hasMissingExplicitDb,
        bool hasReadOnlyOrPermission)
    {
        if (issues.Count == 0)
        {
            return new StartupEnvironmentCheckResult();
        }

        var sb = new StringBuilder();
        sb.AppendLine("تعذر تشغيل البرنامج بسبب مشكلة في صلاحيات الكتابة أو مسارات البيانات:");
        sb.AppendLine();

        foreach (var issue in issues)
        {
            sb.AppendLine($"• [{issue.Area}] {issue.Description}");
            if (!string.IsNullOrWhiteSpace(issue.TargetPath))
            {
                sb.AppendLine($"  المسار: {issue.TargetPath}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("الحلول المقترحة:");
        if (hasReadOnlyOrPermission)
        {
            sb.AppendLine("1) تأكد من وجود صلاحية كتابة على مجلد البيانات الموضح بالأعلى (أو انقل مجلد البرنامج لمكان عليه صلاحية كتابة إذا كنت تستخدم الوضع المحمول).");
            sb.AppendLine("2) اضغط كليك يمين على مجلد البيانات وملف قاعدة البيانات وتأكد من إلغاء علامة «للقراءة فقط» (Read-Only).");
        }

        if (hasMissingExplicitDb)
        {
            sb.AppendLine("• تأكد من توصيل القرص أو وجود ملف قاعدة البيانات في المسار المسجّل داخل ملف settings.json، أو عدّل المسار قبل إعادة التشغيل.");
        }

        return new StartupEnvironmentCheckResult
        {
            Issues = issues,
            HasMissingExplicitDatabasePath = hasMissingExplicitDb,
            HasReadOnlyOrPermissionError = hasReadOnlyOrPermission,
            FormattedArabicMessage = sb.ToString().TrimEnd()
        };
    }
}
