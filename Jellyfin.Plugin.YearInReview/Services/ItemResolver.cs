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
/// <param name="IsEpisode">Whether the item is an episode.</param>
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
    string? SeriesName);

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
                default:
                    // Any other kind (music video, book, trailer) is still counted, by its own name.
                    result[item.Id] = new ResolvedItem(
                        item.Id,
                        string.IsNullOrWhiteSpace(item.Name) ? "Unknown item" : item.Name,
                        false,
                        item.ProductionYear,
                        PickGenres(item.Genres, null),
                        item.RunTimeTicks,
                        null,
                        null);
                    break;
            }
        }

        return result;
    }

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
