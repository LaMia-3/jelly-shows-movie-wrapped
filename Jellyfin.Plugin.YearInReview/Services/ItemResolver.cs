using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>A library item as the report needs it.</summary>
/// <param name="Id">Jellyfin item id.</param>
/// <param name="Name">Display name.</param>
/// <param name="IsEpisode">Whether this belongs on the television side of the report. True for an
/// episode, and also for a series or a season played as itself: what the report splits is films from
/// shows, which is not the same question as "is this row an episode".</param>
/// <param name="ReleaseYear">Release year, when known.</param>
/// <param name="Genres">Genres, inherited from the series for episodes where the episode has none.</param>
/// <param name="RuntimeTicks">Runtime in ticks, when known.</param>
/// <param name="SeriesId">Owning series for an episode.</param>
/// <param name="SeriesName">Owning series name for an episode.</param>
public sealed record ResolvedItem(
    Guid Id,
    string Name,
    bool IsEpisode,
    int? ReleaseYear,
    IReadOnlyList<string> Genres,
    long? RuntimeTicks,
    Guid? SeriesId,
    string? SeriesName)
{
    /// <summary>
    /// Which item to ask for artwork and for a page to open.
    /// </summary>
    /// <remarks>
    /// Anything belonging to a series uses the series. An episode rarely carries a primary image of
    /// its own and the image service does not climb to the parent for one, so asking the episode gave
    /// every show in the report a grey card with a question mark on it, while the films beside them
    /// had posters - the series' posters, which is the art that was there all along.
    /// </remarks>
    public Guid ImageItemId => SeriesId ?? Id;
}

/// <summary>Turns Jellystat item ids into Jellyfin library items.</summary>
public interface IItemResolver
{
    /// <summary>Resolves items, and the series that owns any episodes found.</summary>
    /// <param name="itemIds">Item ids seen in the playback history.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>Resolved items keyed by id. Ids that no longer exist are simply absent.</returns>
    Task<IReadOnlyDictionary<Guid, ResolvedItem>> ResolveAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken);
}

/// <summary>
/// Resolves items through <see cref="ILibraryManager"/>, which is what keeps genres, posters and
/// names honest: they come from the library as it is now, not from a snapshot in another database.
/// </summary>
public sealed class ItemResolver : IItemResolver
{
    // SQLite has a bounded parameter count, and a year of history can name thousands of items.
    private const int ChunkSize = 200;

    private readonly ILibraryManager _libraryManager;

    /// <summary>Initializes a new instance of the <see cref="ItemResolver"/> class.</summary>
    /// <param name="libraryManager">Jellyfin library manager.</param>
    public ItemResolver(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, ResolvedItem>> ResolveAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ResolvedItem>(itemIds.Count);
        if (itemIds.Count == 0)
        {
            return result;
        }

        // GetItemList hits SQLite and can touch the file system for image info, so keep it off the request thread.
        return await Task.Run(() => Resolve(itemIds, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlyDictionary<Guid, ResolvedItem> Resolve(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ResolvedItem>(itemIds.Count);
        var items = new List<BaseItem>();

        foreach (var chunk in Chunk(itemIds, ChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var query = new InternalItemsQuery
            {
                ItemIds = chunk.ToArray(),
                // The count query is pure overhead here.
                EnableTotalRecordCount = false,
                Recursive = true
            };

            items.AddRange(_libraryManager.GetItemList(query));
        }

        // Genres and posters live on the series, not on the episode, so fetch the owners too.
        var seriesIds = items.OfType<Episode>()
            .Select(static e => e.SeriesId)
            .Where(static id => id != Guid.Empty)
            .ToHashSet();

        var seriesById = new Dictionary<Guid, Series>();
        foreach (var chunk in Chunk(seriesIds, ChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var query = new InternalItemsQuery
            {
                ItemIds = chunk.ToArray(),
                EnableTotalRecordCount = false,
                Recursive = true
            };

            foreach (var series in _libraryManager.GetItemList(query).OfType<Series>())
            {
                seriesById[series.Id] = series;
            }
        }

        foreach (var item in items)
        {
            switch (item)
            {
                case Episode episode:
                    seriesById.TryGetValue(episode.SeriesId, out var owner);
                    result[episode.Id] = new ResolvedItem(
                        episode.Id,
                        string.IsNullOrWhiteSpace(episode.Name) ? "Unknown episode" : episode.Name,
                        true,
                        episode.ProductionYear,
                        PickGenres(episode.Genres, owner?.Genres),
                        episode.RunTimeTicks,
                        episode.SeriesId == Guid.Empty ? null : episode.SeriesId,
                        owner?.Name ?? episode.SeriesName ?? episode.FindSeriesName());
                    break;
                case Movie movie:
                    result[movie.Id] = new ResolvedItem(
                        movie.Id,
                        string.IsNullOrWhiteSpace(movie.Name) ? "Unknown movie" : movie.Name,
                        false,
                        movie.ProductionYear,
                        PickGenres(movie.Genres, null),
                        movie.RunTimeTicks,
                        null,
                        null);
                    break;
                case Series series:
                    // A play logged against the series rather than an episode. Jellyfin writes these
                    // for some television, and they are common enough to have filled a real report's
                    // film column. The series reports itself as its own owner, so these rows merge
                    // with the same show's episode rows instead of the show appearing once in each
                    // list with different hours.
                    result[series.Id] = new ResolvedItem(
                        series.Id,
                        string.IsNullOrWhiteSpace(series.Name) ? "Unknown show" : series.Name,
                        true,
                        series.ProductionYear,
                        PickGenres(series.Genres, null),
                        series.RunTimeTicks,
                        series.Id,
                        series.Name);
                    break;
                case Season season:
                    // A season belongs to the show above it, and its hours to that show's total.
                    result[season.Id] = new ResolvedItem(
                        season.Id,
                        string.IsNullOrWhiteSpace(season.Name) ? "Unknown season" : season.Name,
                        true,
                        season.ProductionYear,
                        PickGenres(season.Genres, null),
                        season.RunTimeTicks,
                        season.ParentId == Guid.Empty ? season.Id : season.ParentId,
                        string.IsNullOrWhiteSpace(season.SeriesName) ? season.Name : season.SeriesName);
                    break;
                default:
                    if (IsTelevision(item))
                    {
                        // Reached from the switch above only by a kind that IsTelevision knows about and
                        // the switch does not, which today means nothing. Left in because the answer to
                        // an unforeseen television-shaped item should be the shows side, not the films.
                        result[item.Id] = new ResolvedItem(
                            item.Id,
                            string.IsNullOrWhiteSpace(item.Name) ? "Unknown item" : item.Name,
                            true,
                            item.ProductionYear,
                            PickGenres(item.Genres, null),
                            item.RunTimeTicks,
                            item.ParentId == Guid.Empty ? item.Id : item.ParentId,
                            item.Name);
                    }
                    else
                    {
                        // Music videos, trailers, books. Still counted, by their own name, on the film
                        // side - the honest answer for a thing that is neither, and the one the
                        // television kinds no longer get to hide behind.
                        result[item.Id] = new ResolvedItem(
                            item.Id,
                            string.IsNullOrWhiteSpace(item.Name) ? "Unknown item" : item.Name,
                            false,
                            item.ProductionYear,
                            PickGenres(item.Genres, null),
                            item.RunTimeTicks,
                            null,
                            null);
                    }

                    break;
            }
        }

        return result;
    }

    /// <summary>
    /// Says whether a library item belongs on the television side of the report.
    /// </summary>
    /// <remarks>
    /// Public and separate from the switch above so the harness can put every kind of item to it
    /// without needing a library. That test did not exist, and the fall-through it replaces sent
    /// everything unrecognised to the film column: a live server reported "Taskmaster" - with the
    /// series' genres and the series' year - as the most watched film of the year, at 59 plays,
    /// while the same show sat in the shows list too, built from its episode rows.
    /// </remarks>
    /// <param name="item">Item from the library.</param>
    /// <returns>True for shows, seasons and television-shaped items.</returns>
    public static bool IsTelevision(BaseItem item)
        => item is Episode or Series or Season;

    private static IReadOnlyList<string> PickGenres(string[]? own, string[]? inherited)
    {
        if (own is { Length: > 0 })
        {
            return own;
        }

        return inherited ?? Array.Empty<string>();
    }

    private static IEnumerable<List<T>> Chunk<T>(IEnumerable<T> source, int size)
    {
        var bucket = new List<T>(size);
        foreach (var item in source)
        {
            bucket.Add(item);
            if (bucket.Count == size)
            {
                yield return bucket;
                bucket = new List<T>(size);
            }
        }

        if (bucket.Count > 0)
        {
            yield return bucket;
        }
    }
}
