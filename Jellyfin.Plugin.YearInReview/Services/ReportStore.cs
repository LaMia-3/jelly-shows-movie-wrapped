using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.YearInReview.Models;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>Where the report belongs, and what is stale.</summary>
/// <param name="UserId">Jellyfin user id the report belongs to.</param>
/// <param name="IsMine">Whether that user is the one making the request.</param>
/// <param name="IsAdministrator">Whether that user is an administrator.</param>
public readonly record struct ReportAudience(Guid UserId, bool IsMine, bool IsAdministrator);

/// <summary>Thrown when a report cannot be shown or built. The controller maps it to a status code.</summary>
public abstract class WrappedRequestException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="message">Message for the operator or user.</param>
    /// <param name="statusCode">HTTP status to return.</param>
    protected WrappedRequestException(string message, int statusCode)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>Gets the HTTP status to return.</summary>
    public int StatusCode { get; }
}

/// <summary>The caller may not see this report.</summary>
public sealed class ForbiddenException(string message) : WrappedRequestException(message, StatusCodes.Status403Forbidden);

/// <summary>A dependency is missing or unreachable, so the report cannot be built.</summary>
public sealed class ReportUnavailableException(string message) : WrappedRequestException(message, StatusCodes.Status503ServiceUnavailable);

/// <summary>Reads and writes built reports on disk.</summary>
public interface IReportStore
{
    /// <summary>Loads a cached report.</summary>
    /// <param name="year">Reviewed year.</param>
    /// <param name="userId">User the report belongs to.</param>
    /// <param name="maxAge">Treat reports older than this as missing. Null means never expire.</param>
    /// <returns>The report, or null when absent, unreadable or stale.</returns>
    WrappedReport? Load(int year, Guid userId, TimeSpan? maxAge);

    /// <summary>Writes a report, replacing any earlier one.</summary>
    /// <param name="report">Report to write.</param>
    void Save(WrappedReport report);

    /// <summary>Lists the years this user has a report for, newest first.</summary>
    /// <param name="userId">User to list.</param>
    /// <returns>The years.</returns>
    IReadOnlyList<int> ListYears(Guid userId);

    /// <summary>Lists everyone with a report for a year, for ranking.</summary>
    /// <param name="year">Reviewed year.</param>
    /// <returns>User ids with their total watched seconds.</returns>
    IReadOnlyList<(Guid UserId, long TotalSeconds)> ListTotalsForYear(int year);

    /// <summary>Deletes every cached report.</summary>
    void Clear();
}

/// <summary>
/// Reports are plain JSON on disk, one file per user per year. They are derived data that can be
/// rebuilt at any time, so there is nothing to migrate and nothing to lose by deleting the folder.
/// </summary>
public sealed class ReportStore : IReportStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly string _root;

    /// <summary>Initializes a new instance of the <see cref="ReportStore"/> class.</summary>
    /// <param name="dataPath">Plugin data folder.</param>
    public ReportStore(string dataPath)
    {
        _root = Path.Combine(dataPath, "reports");
    }

    /// <inheritdoc />
    public WrappedReport? Load(int year, Guid userId, TimeSpan? maxAge)
    {
        var path = PathFor(year, userId);
        if (!File.Exists(path))
        {
            return null;
        }

        if (maxAge is { } age && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > age)
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<WrappedReport>(stream, SerializerOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A half-written or older-format file is treated as no report, which rebuilds it.
            return null;
        }
    }

    /// <inheritdoc />
    public void Save(WrappedReport report)
    {
        var directory = Path.Combine(_root, report.Year.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);

        var path = PathFor(report.Year, Guid.Parse(report.UserId));
        var temp = path + ".tmp";

        // Write-then-rename: a crash mid-write leaves the previous report readable rather than a
        // truncated file that the tab renders as empty.
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, report, SerializerOptions);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <inheritdoc />
    public IReadOnlyList<int> ListYears(Guid userId)
    {
        if (!Directory.Exists(_root))
        {
            return Array.Empty<int>();
        }

        var years = new List<int>();
        foreach (var directory in Directory.EnumerateDirectories(_root))
        {
            var file = Path.Combine(directory, userId.ToString("N", CultureInfo.InvariantCulture) + ".json");
            if (int.TryParse(Path.GetFileName(directory), NumberStyles.Integer, CultureInfo.InvariantCulture, out var year)
                && File.Exists(file))
            {
                years.Add(year);
            }
        }

        years.Sort(static (a, b) => b.CompareTo(a));
        return years;
    }

    /// <inheritdoc />
    public IReadOnlyList<(Guid UserId, long TotalSeconds)> ListTotalsForYear(int year)
    {
        var directory = Path.Combine(_root, year.ToString(CultureInfo.InvariantCulture));
        if (!Directory.Exists(directory))
        {
            return Array.Empty<(Guid, long)>();
        }

        var totals = new List<(Guid, long)>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var userId))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(file);
                using var document = JsonDocument.Parse(stream);
                if (document.RootElement.TryGetProperty("totals", out var totalsElement)
                    && totalsElement.TryGetProperty("totalSeconds", out var seconds))
                {
                    totals.Add((userId, seconds.GetInt64()));
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or FormatException)
            {
                // Skip unreadable reports; the rank is computed from whatever is legible.
            }
        }

        return totals;
    }

    /// <inheritdoc />
    public void Clear()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string PathFor(int year, Guid userId)
        => Path.Combine(_root, year.ToString(CultureInfo.InvariantCulture), userId.ToString("N", CultureInfo.InvariantCulture) + ".json");
}
