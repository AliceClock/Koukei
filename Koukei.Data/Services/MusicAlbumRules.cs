using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal static class MusicAlbumRules
{
    internal const string Required = "Music requires an existing album or a named album draft.";

    public static async Task AssignAsync(KoukeiDbContext context, Music music,
        Guid? existingId, Guid? draftId, string? draftName, CancellationToken token, string? albumArtist = null, int? albumYear = null,
        Guid? destinationLibraryId = null)
    {
        if (existingId == Guid.Empty || draftId == Guid.Empty ||
            (existingId is null) == (draftId is null) ||
            (draftId is not null && string.IsNullOrWhiteSpace(draftName)))
            throw new InvalidOperationException(Required);

        var id = existingId ?? draftId!.Value;
        var album = context.MusicAlbums.Local.FirstOrDefault(value => value.Id == id)
            ?? await context.MusicAlbums.SingleOrDefaultAsync(value => value.Id == id, token);
        var libraries = Array.Empty<Guid>();
        if (draftId is not null)
        {
            libraries = destinationLibraryId is { } requestedLibrary
                ? [requestedLibrary]
                : music.LibraryMemberships.Select(link => link.LibraryId)
                    .Concat(await context.LibraryMemberships.Where(link => link.ItemId == music.Id)
                        .Select(link => link.LibraryId).ToListAsync(token)).Distinct().ToArray();
            if (libraries.Length > 1)
                throw new InvalidOperationException("Select a destination library before creating an album for a shared track.");
            if (album is not null)
            {
                var existingLibraries = album.LibraryMemberships.Select(link => link.LibraryId)
                    .Concat(await context.LibraryMemberships.Where(link => link.ItemId == album.Id)
                        .Select(link => link.LibraryId).ToListAsync(token)).ToHashSet();
                if (!existingLibraries.SetEquals(libraries))
                    throw new InvalidOperationException("The album draft belongs to another library. Select the existing album explicitly to reuse it.");
            }
        }
        if (album is null)
        {
            if (existingId is not null || await context.MediaItems.AnyAsync(value => value.Id == id, token))
                throw new InvalidOperationException("The selected music album does not exist.");
            album = new MusicAlbum { Id = id, Name = draftName!.Trim(), SortName = draftName.Trim(),
                ProductionYear = albumYear,
                LibraryMemberships = libraries.Select(libraryId => new LibraryMembership { LibraryId = libraryId }).ToList() };
            context.MusicAlbums.Add(album);
            // Imported free-form album artist text is not an identity assignment.
        }
        else if (draftId is not null && album.Name != draftName!.Trim())
            throw new InvalidOperationException("The album draft has changed. Select the existing album to rename it.");

        if (string.IsNullOrWhiteSpace(album.Name)) throw new InvalidOperationException(Required);
        music.SetParentId(album.Id);
        music.AlbumTitle = album.Name;
    }
}
