using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Kumburgaz.Web.Models;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Kumburgaz.Web.Services;

public class BackupService(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ILogger<BackupService> logger)
{
    private static readonly byte[] SqliteHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly byte[] PgCustomDumpHeader = Encoding.ASCII.GetBytes("PGDMP");

    public string BackupDirectory
    {
        get
        {
            var configured = configuration["Backups:Directory"];
            var path = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(environment.ContentRootPath, "App_Data", "Backups")
                : configured;
            return Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path);
        }
    }

    public IReadOnlyList<BackupFileViewModel> ListBackups()
    {
        Directory.CreateDirectory(BackupDirectory);
        return Directory.GetFiles(BackupDirectory)
            .Select(x => new FileInfo(x))
            .OrderByDescending(x => x.LastWriteTimeUtc)
            .Select(x => new BackupFileViewModel
            {
                FileName = x.Name,
                Size = x.Length,
                CreatedAt = x.LastWriteTimeUtc
            })
            .ToList();
    }

    public async Task<string> CreateBackupAsync(string reason, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(BackupDirectory);
        var connectionString = configuration.GetConnectionString("DefaultConnection") ?? string.Empty;
        var safeReason = SanitizeReason(reason);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");

        if (IsSqlite(connectionString))
        {
            var source = ResolveSqlitePath(connectionString);
            var target = Path.Combine(BackupDirectory, $"kumburgaz-{safeReason}-{stamp}.db");
            await BackupSqliteDatabaseAsync(source, target, cancellationToken);
            return target;
        }

        var pgTarget = Path.Combine(BackupDirectory, $"kumburgaz-{safeReason}-{stamp}.dump");
        await RunProcessAsync(
            GetPgToolPath("PgDumpPath", "PG_DUMP_PATH", "pg_dump"),
            BuildPgDumpArgList(connectionString, pgTarget),
            ExtractPgPassword(connectionString),
            cancellationToken);
        return pgTarget;
    }

    public async Task RestoreAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection") ?? string.Empty;

        if (IsSqlite(connectionString))
        {
            await EnsureHeaderMatchesAsync(filePath, SqliteHeader, "Geçerli bir SQLite yedek dosyası değil.", cancellationToken);
            await CreateBackupAsync("restore-oncesi", cancellationToken);

            var target = ResolveSqlitePath(connectionString);
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                var sidecar = target + suffix;
                if (File.Exists(sidecar))
                {
                    File.Delete(sidecar);
                }
            }

            File.Copy(filePath, target, overwrite: true);
            return;
        }

        await EnsureHeaderMatchesAsync(filePath, PgCustomDumpHeader, "Geçerli bir PostgreSQL (.dump) yedek dosyası değil.", cancellationToken);
        await CreateBackupAsync("restore-oncesi", cancellationToken);
        await RunProcessAsync(
            GetPgToolPath("PgRestorePath", "PG_RESTORE_PATH", "pg_restore"),
            BuildPgRestoreArgList(connectionString, filePath),
            ExtractPgPassword(connectionString),
            cancellationToken);
    }

    public string ResolveBackupPath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new FileNotFoundException("Yedek dosya adı belirtilmedi.");
        }

        var safeFile = Path.GetFileName(fileName);
        if (!string.Equals(safeFile, fileName, StringComparison.Ordinal))
        {
            throw new FileNotFoundException("Geçersiz yedek dosya adı.", safeFile);
        }

        var ext = Path.GetExtension(safeFile);
        if (!string.Equals(ext, ".dump", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".db", StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException("Desteklenmeyen yedek dosya uzantısı.", safeFile);
        }

        var fullPath = Path.Combine(BackupDirectory, safeFile);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Yedek bulunamadı.", safeFile);
        }

        return fullPath;
    }

    public void PruneOldBackups()
    {
        if (!Directory.Exists(BackupDirectory))
        {
            return;
        }

        var retentionDays = int.TryParse(configuration["Backups:RetentionDays"], out var days) ? days : 30;
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        foreach (var file in Directory.GetFiles(BackupDirectory).Select(x => new FileInfo(x)).Where(x => x.LastWriteTimeUtc < cutoff))
        {
            try
            {
                file.Delete();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Yedek silinemedi: {File}", file.FullName);
            }
        }
    }

    private static async Task BackupSqliteDatabaseAsync(string sourcePath, string targetPath, CancellationToken ct)
    {
        await using var sourceConnection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());
        await using var targetConnection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = targetPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());

        await sourceConnection.OpenAsync(ct);
        await targetConnection.OpenAsync(ct);
        sourceConnection.BackupDatabase(targetConnection);
    }

    private static async Task EnsureHeaderMatchesAsync(string filePath, byte[] expectedHeader, string errorMessage, CancellationToken ct)
    {
        var header = new byte[expectedHeader.Length];
        await using var stream = File.OpenRead(filePath);
        var read = await stream.ReadAtLeastAsync(header, expectedHeader.Length, throwOnEndOfStream: false, ct);
        if (read < expectedHeader.Length || !header.AsSpan().SequenceEqual(expectedHeader))
        {
            throw new InvalidOperationException(errorMessage);
        }
    }

    private static string SanitizeReason(string? reason)
    {
        var chars = (reason ?? "manuel")
            .Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            .ToArray();
        return chars.Length == 0 ? "manuel" : new string(chars);
    }

    private string ResolveSqlitePath(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var dataSource = builder.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource))
        {
            throw new InvalidOperationException("SQLite Data Source bulunamadı.");
        }

        return Path.IsPathRooted(dataSource) ? dataSource : Path.Combine(environment.ContentRootPath, dataSource);
    }

    private static bool IsSqlite(string connectionString)
        => connectionString.TrimStart().StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> BuildPgDumpArgList(string connectionString, string target)
    {
        var args = BuildPgConnectionArgList(connectionString);
        args.Add("-Fc");
        args.Add("-f");
        args.Add(target);
        return args;
    }

    public static IReadOnlyList<string> BuildPgRestoreArgList(string connectionString, string source)
    {
        var args = BuildPgConnectionArgList(connectionString);
        args.Add("--clean");
        args.Add("--if-exists");
        args.Add("--no-owner");
        args.Add("--no-privileges");
        args.Add(source);
        return args;
    }

    private string GetPgToolPath(string configKey, string environmentKey, string defaultTool)
        => Environment.GetEnvironmentVariable(environmentKey)
            ?? configuration[$"Backups:{configKey}"]
            ?? defaultTool;

    private static List<string> BuildPgConnectionArgList(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var host = string.IsNullOrWhiteSpace(builder.Host) ? "localhost" : builder.Host;
        var port = builder.Port > 0 ? builder.Port.ToString() : "5432";
        var username = builder.Username ?? string.Empty;
        var database = builder.Database ?? string.Empty;

        return ["-h", host, "-p", port, "-U", username, "-d", database];
    }

    private static string? ExtractPgPassword(string connectionString)
        => new NpgsqlConnectionStringBuilder(connectionString).Password;

    public static async Task RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? pgPassword,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(fileName)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in arguments)
        {
            start.ArgumentList.Add(arg);
        }

        if (!string.IsNullOrWhiteSpace(pgPassword))
        {
            start.Environment["PGPASSWORD"] = pgPassword;
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException($"{fileName} başlatılamadı.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"{fileName} bulunamadı veya çalıştırılamadı. PostgreSQL yedeği almak için container içine postgresql-client kurulmalı ya da Backups:{(fileName.Contains("restore", StringComparison.OrdinalIgnoreCase) ? "PgRestorePath" : "PgDumpPath")} ile tam binary yolu verilmelidir.",
                ex);
        }

        using (process)
        {
            // Pipe tamponu (~64 KB) dolup alt sürecin kilitlenmemesi için stdout/stderr eşzamanlı tüketilir.
            var stdOutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            _ = await stdOutTask;
            var error = await stdErrTask;

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"{fileName} başarısız: {error}");
            }
        }
    }
}
