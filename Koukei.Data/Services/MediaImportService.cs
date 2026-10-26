using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>
/// The one local import write path. It receives a completed in-memory probe and
/// commits one semantic media aggregate transactionally; it never stages an
/// import job or creates provisional files before confirmation.
/// </summary>
internal sealed class MediaImportService(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    private void ClearImportTracking()
    {
        foreach (var entry in context.ChangeTracker.Entries().ToArray())
            if (entry.Entity is not (Tag or Genre or Rating)) entry.State = EntityState.Detached;
    }

    public async Task<IReadOnlyList<DirectMediaImportPathMatch>> PreflightPathsAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default,
        Guid? libraryId = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var normalized = paths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => PathNormalizer.Normalize(Path.GetFullPath(path.Trim())))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (normalized.Length == 0) return [];

        var result = new List<DirectMediaImportPathMatch>();
        foreach (var batch in normalized.Chunk(400))
        {
            var files = await FileLocationLookup.Files(context, batch).AsNoTracking().IgnoreAutoIncludes()
                .Select(file => new { file.Id, file.Path,
                    Role = file.VersionParts.Any() ? MediaFileRole.Playable :
                        file.LinkedImages.Any() ? MediaFileRole.Artwork : MediaFileRole.Other }).ToListAsync(cancellationToken);
            if (files.Count == 0) continue;
            var ids = files.Select(file => file.Id).ToArray();
            // Keep the returned rows bounded by the path batch, even for widely shared files.
            var owners = await context.VersionParts.AsNoTracking()
                .Where(part => ids.Contains(part.FileId) &&
                    (libraryId == null || part.Version.Item.LibraryMemberships.Any(link => link.LibraryId == libraryId)))
                .Select(part => new { part.FileId, part.Version.ItemId }).Distinct()
                .GroupBy(part => part.FileId)
                .Select(group => new { FileId = group.Key, Count = group.Count(), ItemId = group.Min(part => part.ItemId) })
                .ToDictionaryAsync(group => group.FileId, cancellationToken);
            foreach (var file in files)
            {
                owners.TryGetValue(file.Id, out var owner);
                result.Add(new DirectMediaImportPathMatch
                {
                    Path = file.Path, MediaFileId = file.Id,
                    MediaItemId = owner?.Count == 1 ? owner.ItemId : null,
                    Role = owner is not null ? MediaFileRole.Playable : file.Role
                });
            }
        }
        return result;
    }

    public async Task<DirectMediaImportTargetSnapshot> ReadTargetSnapshotAsync(
        DirectMediaImportRequest request, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var probe = request.Probe;
        ArgumentNullException.ThrowIfNull(probe);
        var file = probe.File;
        ArgumentNullException.ThrowIfNull(file);
        // All path owners, matching seasons and ancestors must come from one
        // database snapshot. A caller-owned transaction remains caller-owned.
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var explicitIds = new[] { request.ExistingAlbumId, request.ExistingCollectionId,
            request.ExistingMediaItemId, request.RelatedOwnerItemId, request.ExistingSeasonId }.OfType<Guid>().Distinct().ToArray();
        var seeds = explicitIds.Concat(new[] { request.NewAlbumDraftId, request.NewCollectionDraftId }
            .OfType<Guid>()).ToHashSet();
        if (file.Path is { Length: > 0 } path)
        {
            var files = await FileLocationLookup.Files(context, [PathNormalizer.Normalize(Path.GetFullPath(path.Trim()))])
                .AsNoTracking().IgnoreAutoIncludes().Select(x => x.Id).ToArrayAsync(token);
            foreach (var id in await context.VersionParts.AsNoTracking().Where(x => files.Contains(x.FileId))
                .Select(x => x.Version.ItemId).Distinct().ToArrayAsync(token)) seeds.Add(id);
        }
        if (request.ExistingSeasonId is null && probe.Media?.Kind == MediaItemKind.TvEpisode &&
            (request.ExistingCollectionId ?? request.NewCollectionDraftId) is { } seriesId)
        {
            foreach (var id in await context.TvSeasons.AsNoTracking().Where(x => x.Membership != null &&
                x.Membership.ParentId == seriesId && x.IndexNumber == request.ParentIndexNumber)
                .Select(x => x.Id).ToArrayAsync(token)) seeds.Add(id);
        }
        var json = System.Text.Json.JsonSerializer.Serialize(seeds.Select(x => x.ToString().ToUpperInvariant()));
        var rows = await context.Database.SqlQuery<DirectMediaImportTargetRevision>($"""
            WITH RECURSIVE affected(Id) AS (
                SELECT value FROM json_each({json})
                UNION SELECT m.ParentId FROM MediaMembership m JOIN affected a ON m.ChildId = a.Id
            ) SELECT item.Id, item.Revision, item.ItemKind AS Kind, edge.ParentId
                FROM MediaItems item JOIN affected a ON a.Id = item.Id
                LEFT JOIN MediaMembership edge ON edge.ChildId = item.Id
            """).ToListAsync(token);
        var libraryRevision = request.LibraryId is { } libraryId
            ? await context.MediaLibraries.AsNoTracking().Where(x => x.Id == libraryId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token) : null;
        // Formal inclusion is independent of physical discovery. Protect every
        // library containing an affected item or ancestor, plus the explicit target.
        var affectedIds = rows.Select(x => x.Id).ToArray();
        var libraries = await context.MediaLibraries.AsNoTracking()
            .Where(library => library.Id == request.LibraryId || context.LibraryMemberships.Any(
                link => link.LibraryId == library.Id && affectedIds.Contains(link.ItemId)))
            .Select(library => new DirectMediaImportLibraryRevision(library.Id, library.Revision))
            .ToListAsync(token);
        var playlistRevision = request.PlaylistId is { } playlistId
            ? await context.Playlists.AsNoTracking().Where(x => x.Id == playlistId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token) : null;
        var inventoryPaths = file.Attachments
            .Where(x => x.Role is not MediaFileRole.Playable and not MediaFileRole.Artwork).Select(x => x.Path)
            .Append(file.Path).Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => PathNormalizer.Normalize(Path.GetFullPath(x.Trim()))).ToArray();
        var inventory = await ImportInventorySnapshotReader.ReadAsync(context, inventoryPaths, [], [], token);
        var found = rows.Select(x => x.Id).ToHashSet();
        if (owned is not null) await owned.CommitAsync(token);
        return new()
        {
            Libraries = libraries.OrderBy(x => x.Id).ToArray(),
            Media = rows.OrderBy(x => x.Id).ToArray(),
            MissingExplicitMediaIds = explicitIds.Where(x => !found.Contains(x)).OrderBy(x => x).ToArray(),
            LibraryRevision = libraryRevision, PlaylistRevision = playlistRevision, InventoryFingerprint = inventory
        };
    }

    public async Task<DirectMediaImportCommitResult> CommitDirectAsync(
        DirectMediaImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before importing media.");
        ClearImportTracking();
        try
        {
            Validate(request);
        }
        catch (MediaImportCommitException exception)
        {
            return Failed(exception);
        }

        // Re-read once after a unique normalized-path collision so an external
        // concurrent import cannot turn into a generic database error.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var owned = context.Database.CurrentTransaction is null
                ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
            var transaction = owned ?? context.Database.CurrentTransaction!;
            var savepoint = "direct_import_" + Guid.NewGuid().ToString("N");
            if (owned is null) await transaction.CreateSavepointAsync(savepoint, cancellationToken);
            var savedChanges = false;
            EventHandler<SavedChangesEventArgs> observeSave = (_, args) => savedChanges |= args.EntitiesSavedCount > 0;
            context.SavedChanges += observeSave;
            async Task RollbackAsync()
            {
                if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
                else
                {
                    await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                    await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
                }
                context.ChangeTracker.Clear();
            }
            try
            {
                await ValidateImportTargetsAsync(request, cancellationToken);
                if (request.DuplicateResolution != MediaImportDuplicateResolution.Skip)
                    await ValidateConfirmedTargetsAsync(request, cancellationToken);
                var result = await CommitCoreAsync(request, cancellationToken);
                if (request.LibraryId is { } libraryId && result.MediaItemId is { } itemId &&
                    !await context.LibraryMemberships.AnyAsync(x => x.LibraryId == libraryId && x.ItemId == itemId, cancellationToken))
                {
                    context.LibraryMemberships.Add(new LibraryMembership { LibraryId = libraryId, ItemId = itemId });
                    var now = DateTimeOffset.UtcNow;
                    if (await context.MediaLibraries.Where(x => x.Id == libraryId && x.Revision == request.ExpectedLibraryRevision)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.Revision, x => x.Revision + 1)
                            .SetProperty(x => x.DateLastSaved, now), cancellationToken) != 1)
                        throw new MediaImportCommitException("library.conflict", "The library changed after import was prepared.");
                }
                await context.SaveChangesAsync(cancellationToken);
                result.HasChanges = savedChanges;
                if (owned is not null) await transaction.CommitAsync(cancellationToken);
                else await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
                return result;
            }
            catch (DbUpdateException exception) when (attempt == 0 && IsUniquePathViolation(exception))
            {
                await RollbackAsync();
            }
            catch (MediaImportCommitException exception)
            {
                await RollbackAsync();
                return Failed(exception);
            }
            catch
            {
                await RollbackAsync();
                throw;
            }
            finally
            {
                context.SavedChanges -= observeSave;
                ClearImportTracking();
            }
        }

        return new DirectMediaImportCommitResult
        {
            Status = DirectMediaImportCommitStatus.Failed,
            ErrorCode = "duplicate.path-race",
            ErrorMessage = "该文件在导入过程中已被其他操作注册，请重新检查后再试。"
        };
    }

    private async Task<DirectMediaImportCommitResult> CommitCoreAsync(
        DirectMediaImportRequest request,
        CancellationToken cancellationToken)
    {
        if (request.DuplicateResolution == MediaImportDuplicateResolution.Skip)
        {
            return new DirectMediaImportCommitResult { Status = DirectMediaImportCommitStatus.Skipped };
        }

        var metadata = request.Probe.Media!;
        var mainPath = Path.GetFullPath(request.Probe.File.Path.Trim());
        var mainNormalized = PathNormalizer.Normalize(mainPath);
        var attachments = request.Probe.File.Attachments
            .Where(attachment => attachment.Role is not MediaFileRole.Playable and not MediaFileRole.Artwork)
            .Select(attachment => new AttachmentCandidate(attachment, Path.GetFullPath(attachment.Path.Trim())))
            .Where(candidate => !string.Equals(PathNormalizer.Normalize(candidate.Path), mainNormalized, StringComparison.Ordinal))
            .GroupBy(candidate => PathNormalizer.Normalize(candidate.Path), StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var requestedPaths = attachments.Select(candidate => PathNormalizer.Normalize(candidate.Path))
            .Append(mainNormalized)
            .ToArray();
        var known = await FileLocationLookup.Files(context, requestedPaths)
            .Include(file => file.MetadataSnapshot)
            .Include(file => file.MediaStreams)
            .ToListAsync(cancellationToken);
        var byPath = known.ToDictionary(file => file.NormalizedPath, StringComparer.Ordinal);
        byPath.TryGetValue(mainNormalized, out var playableFile);

        var explicitTarget = request.DuplicateResolution is MediaImportDuplicateResolution.UseExisting or MediaImportDuplicateResolution.AttachAsVersion;
        var existingOwners = playableFile is null || explicitTarget ? [] : await context.VersionParts
            .Where(part => part.FileId == playableFile.Id &&
                (request.LibraryId == null || part.Version.Item.LibraryMemberships.Any(link => link.LibraryId == request.LibraryId)))
            .Select(part => part.Version.ItemId)
            .Distinct().ToListAsync(cancellationToken);
        Guid? resolvedOwner = existingOwners.Count switch
        {
            0 => null,
            1 => existingOwners[0],
            _ when request.ExistingMediaItemId is { } selected && existingOwners.Contains(selected) => selected,
            _ => throw new MediaImportCommitException("duplicate.target-required", "请选择该共享文件所属的现有媒体。")
        };
        if (resolvedOwner is { } existingMainItemId)
        {
            var existingMedia = await context.MediaItems.SingleAsync(
                item => item.Id == existingMainItemId,
                cancellationToken);
            ValidateExistingIdentity(existingMedia, request, metadata.Kind);
            if (request.RelatedOwnerItemId is not null &&
                (request.ExistingMediaItemId != existingMainItemId || request.ExpectedItemRevision != existingMedia.Revision))
                throw new MediaImportCommitException("duplicate.target-conflict", "The existing video changed after import was prepared.");
            await RepairMissingStructureAsync(
                existingMedia,
                metadata.Kind,
                request,
                cancellationToken);
            if (request.RelatedOwnerItemId is { } existingRelatedOwnerItemId)
            {
                await ApplyRelatedVideoAsync(
                    existingMedia,
                    existingRelatedOwnerItemId,
                    request.RelatedVideoKind ?? MediaRelatedVideoKind.Other,
                    cancellationToken);
            }
            if (request.PlaylistId is { } playlistId)
            {
                await AddToPlaylistAsync(playlistId, existingMainItemId, request.ExpectedPlaylistRevision, cancellationToken);
            }
            return new DirectMediaImportCommitResult
            {
                Status = DirectMediaImportCommitStatus.Existing,
                MediaItemId = existingMainItemId
            };
        }

        if (request.DuplicateResolution == MediaImportDuplicateResolution.UseExisting)
        {
            var existingId = request.ExistingMediaItemId ?? throw new MediaImportCommitException(
                "duplicate.target-required", "请选择要复用的现有媒体。");
            var existing = await context.MediaItems.SingleOrDefaultAsync(item => item.Id == existingId, cancellationToken);
            if (existing is null)
            {
                throw new MediaImportCommitException("duplicate.target-missing", "选择的现有媒体已不存在。");
            }
            ValidateExistingIdentity(existing, request, metadata.Kind);
            await RepairMissingStructureAsync(existing, metadata.Kind, request, cancellationToken);
            if (request.RelatedOwnerItemId is { } ownerId)
                await ApplyRelatedVideoAsync(existing, ownerId, request.RelatedVideoKind ?? MediaRelatedVideoKind.Other, cancellationToken);
            if (request.PlaylistId is { } playlistId)
            {
                await AddToPlaylistAsync(playlistId, existingId, request.ExpectedPlaylistRevision, cancellationToken);
            }
            return new DirectMediaImportCommitResult
            {
                Status = DirectMediaImportCommitStatus.Existing,
                MediaItemId = existingId
            };
        }

        var attachingVersion = request.DuplicateResolution == MediaImportDuplicateResolution.AttachAsVersion;
        MediaItem target;
        if (attachingVersion)
        {
            var targetId = request.ExistingMediaItemId ?? throw new MediaImportCommitException(
                "duplicate.target-required", "请选择要附加此版本的现有媒体。");
            target = await context.MediaItems
                .FirstOrDefaultAsync(item => item.Id == targetId, cancellationToken)
                ?? throw new MediaImportCommitException("duplicate.target-missing", "选择的现有媒体已不存在。");
            ValidateExistingIdentity(target, request, metadata.Kind);
        }
        else
        {
            target = MediaItemFactory.CreatePlayable(metadata.Kind);
            ApplySemanticFields(target, metadata, request);
            PrimaryMediaCategories.Validate(request.PrimaryCategory);
            MediaContentForms.Validate(request.ContentForm);
            target.PrimaryCategory = request.PrimaryCategory;
            target.PrimaryCategoryOrigin = request.PrimaryCategory is null ? null : request.IsPrimaryCategoryFromMetadata ? PrimaryCategoryOrigin.Metadata : PrimaryCategoryOrigin.User;
            target.ContentForm = request.ContentForm ?? metadata.Kind switch
            {
                MediaItemKind.Movie => "movie", MediaItemKind.TvEpisode => "episode", MediaItemKind.Music => "music_track",
                MediaItemKind.MusicVideo => "music_video", MediaItemKind.AudioBook => "audiobook", MediaItemKind.RadioEpisode => "radio_episode", _ => null
            };
            if (request.RequiredPrimaryCategory is { } required && target.PrimaryCategory != required)
                throw new MediaImportCommitException("duplicate.category-conflict", "The item does not belong to the import workspace.");
            context.MediaItems.Add(target);
        }

        if (attachingVersion && request.ExistingSeasonId is not null)
            await RepairMissingStructureAsync(target, metadata.Kind, request, cancellationToken);
        if (target is Music) await ApplyMusicAlbumAsync(target, request, cancellationToken);

        var newPlayable = playableFile is null;
        playableFile ??= new MediaFile { DateDiscovered = DateTimeOffset.UtcNow };
        if (newPlayable) context.MediaFiles.Add(playableFile);
        ApplyPlayableFacts(
            playableFile,
            request.Probe.File,
            mainPath);
        MediaProbeSnapshot.Capture(playableFile, request.Probe.Media);
        var versionPart = target.ConfigureFileVersion(playableFile.Id, request.VersionLabel, request.EditionName, request.PartIndex, request.VersionDraftId);
        versionPart.File = playableFile;
        var detectedClass = request.Probe.File.Streams.Any(s => s.Type == MediaStreamType.Video) || request.Probe.File.Width > 0 ? MediaType.Video : MediaType.Audio;
        var version = target.Versions.Single(v => v.Parts.Contains(versionPart));
        if (version.MediaClass != MediaType.Unknown && version.MediaClass != detectedClass)
            throw new MediaImportCommitException("version.media-class-conflict", "Put audio and video into separate versions.");
        version.MediaClass = detectedClass;
        versionPart.AssociationSource = MediaFileAssociationSource.User;
        versionPart.AssociationConfidence = MediaOrganizationConfidence.Exact;
        if (!attachingVersion || target.GetDefaultFileId() is null)
        {
            
            target.SetDefaultFileId(playableFile.Id);
        }

        context.MediaStreams.RemoveRange(playableFile.MediaStreams);
        playableFile.MediaStreams.Clear();
        foreach (var streamProbe in request.Probe.File.Streams)
        {
            if (MediaItemFactory.CreateStream(streamProbe) is not { } stream) continue;
            stream.MediaFile = playableFile;
            stream.MediaFileId = playableFile.Id;
            playableFile.MediaStreams.Add(stream);
        }
        AddSyntheticStream(playableFile, request.Probe.File, detectedClass == MediaType.Video ? MediaItemKind.Video : MediaItemKind.Audio);

        var warnings = new List<DirectMediaImportIssue>();
        if (!attachingVersion)
            await ApplyImportedPeopleAsync(target, request.People, mainPath, warnings, cancellationToken);
        // A new album draft is linked by ID only, so its navigation is not fixed up yet; find it among tracked albums.
        if (request.AlbumPeople.IsSpecified && target is Music { Membership: { } membership } &&
            (membership.Parent as MusicAlbum ?? context.MusicAlbums.Local.FirstOrDefault(album => album.Id == membership.ParentId)) is { } newAlbum &&
            context.Entry(newAlbum).State == EntityState.Added)
        {
            // The outer import transaction remains open. Flush the first identity set so
            // the album resolver can reuse provider bindings created for the track.
            await context.SaveChangesAsync(cancellationToken);
            await ApplyImportedPeopleAsync(newAlbum, request.AlbumPeople, mainPath, warnings, cancellationToken);
        }
        foreach (var candidate in attachments)
        {
            var normalized = PathNormalizer.Normalize(candidate.Path);
            byPath.TryGetValue(normalized, out var attachment);
            if (attachment is not null && await context.VersionParts.AnyAsync(part => part.FileId == attachment.Id, cancellationToken))
            {
                warnings.Add(new DirectMediaImportIssue
                {
                    Code = "attachment.is-playable",
                    Path = candidate.Path,
                    Message = "该文件已用作播放分段，已跳过附件关联。"
                });
                continue;
            }

            var newAttachment = attachment is null;
            attachment ??= new MediaFile { DateDiscovered = DateTimeOffset.UtcNow };
            if (newAttachment)
            {
                ApplyAttachmentFacts(attachment, candidate.Probe, candidate.Path);
                context.MediaFiles.Add(attachment);
            }
            if (!await context.FileAttachments.AnyAsync(link => link.OwnerFileId == playableFile.Id && link.AttachmentFileId == attachment.Id && link.Role == candidate.Probe.Role, cancellationToken))
                playableFile.AttachmentLinks.Add(new FileAttachment { OwnerFile = playableFile, OwnerFileId = playableFile.Id,
                    AttachmentFile = attachment, AttachmentFileId = attachment.Id, Role = candidate.Probe.Role });
        }

        if (!attachingVersion)
        {
            await ApplyStructureAsync(target, new ImportStructure(request), cancellationToken);
        }
        if (request.RelatedOwnerItemId is { } relatedOwnerItemId)
        {
            await ApplyRelatedVideoAsync(
                target,
                relatedOwnerItemId,
                request.RelatedVideoKind ?? MediaRelatedVideoKind.Other,
                cancellationToken);
        }
        if (request.PlaylistId is { } destinationPlaylistId)
        {
            await AddToPlaylistAsync(destinationPlaylistId, target.Id, request.ExpectedPlaylistRevision, cancellationToken);
        }

        return new DirectMediaImportCommitResult
        {
            Status = DirectMediaImportCommitStatus.Imported,
            MediaItemId = target.Id,
            Warnings = warnings
        };
    }

    private async Task ApplyImportedPeopleAsync(MediaItem item, MetadataValue<IReadOnlyList<MetadataPersonValue>> value,
        string path, List<DirectMediaImportIssue> warnings, CancellationToken token)
    {
        if (!value.IsSpecified) return;
        try
        {
            var resolved = await new MetadataPersonResolver(context).ResolveAsync(item.Id,
                (value.Value ?? []).OrderBy(credit => credit.SortOrder).ToArray(), token);
            context.People.AddRange(resolved.NewPeople);
            context.AddRange(resolved.Profiles);
            var credits = resolved.Credits.Select(entry =>
            {
                var person = context.People.Local.FirstOrDefault(person => person.Id == entry.Person.Id);
                if (person is null) { person = entry.Person; context.Attach(person); }
                return (person, entry.Credit.Role, entry.Credit.RoleName, entry.Credit.CreditedAs);
            }).ToArray();
            MediaCreditAssociationStore.ReplaceLinks(context, item, credits);
            foreach (var field in MediaCreditProjection.HasArtistProjection(item.Kind)
                ? new[] { MetadataField.People, MetadataField.Artist } : new[] { MetadataField.People })
            {
                var source = new MediaMetadataFieldSource { ItemId = item.Id, Field = field,
                    SourceKind = MetadataSourceKind.LocalNfo, ProviderKey = "nfo", DateApplied = DateTimeOffset.UtcNow };
                item.MetadataFieldSources.Add(source);
                context.MediaMetadataFieldSources.Add(source);
            }
        }
        catch (MetadataPersonIdentityException)
        {
            warnings.Add(new() { Code = "CreditAssociation_IdentityRequired", Path = path, Message = "CreditAssociation_IdentityRequired" });
        }
    }

    private async Task RepairMissingStructureAsync(
        MediaItem existing,
        MediaItemKind requestedKind,
        DirectMediaImportRequest request,
        CancellationToken cancellationToken)
    {
        await ApplyMusicAlbumAsync(existing, request, cancellationToken);
        if (existing is TvEpisode selectedEpisode && request.ExistingSeasonId is { } selectedSeasonId)
        {
            await ReadSelectedSeasonAsync(request.ExistingCollectionId ?? request.NewCollectionDraftId!.Value,
                selectedSeasonId, request.ParentIndexNumber, cancellationToken);
            if (selectedEpisode.Membership is { } current && current.ParentId != selectedSeasonId)
                throw new MediaImportCommitException("season.target-conflict", "The existing episode already belongs to another season.");
        }
        // An exact-path match is normally immutable, but older import paths could
        // leave episodes without the series/season hierarchy required by the TV
        // poster view. Repair only that missing relationship; never move an
        // already organized episode or overwrite its curated metadata.
        if (existing is not TvEpisode episode ||
            requestedKind != MediaItemKind.TvEpisode ||
            (episode.Membership == null ? (Guid?)null : episode.Membership.ParentId) is not null)
        {
            return;
        }

        await ApplyStructureAsync(existing, new ImportStructure(request), cancellationToken);
    }

    private static void ApplySemanticFields(
        MediaItem target,
        MediaItemProbeMetadata metadata,
        DirectMediaImportRequest request)
    {
        target.Name = metadata.Name.Trim();
        target.SortName = target.Name;
        target.DateCreated = metadata.DateCreated;
        target.ProductionYear = request.ProductionYear;
        target.IdentificationStatus = MediaIdentificationStatus.Identified;
        target.MetadataStatus = MediaMetadataStatus.NotStarted;
        target.OrganizationStatus = MediaItemFactory.GetInitialOrganizationStatus(target.Kind);
        if (target is Audio audio)
        {
            audio.AlbumTitle = Normalize(metadata.Album);
        }
    }

    private static void ApplyPlayableFacts(
        MediaFile file,
        MediaFileProbeResult probe,
        string fullPath)
    {
        file.Path = fullPath;
        
        file.FileName = Path.GetFileName(fullPath);
        file.Extension = Normalize(probe.Extension) ?? Path.GetExtension(fullPath);
        file.Container = Normalize(probe.Container);
        file.MimeType = Normalize(probe.MimeType);
        file.FileSize = probe.FileSize;
        file.FileCreatedAt = probe.FileCreatedAt;
        file.FileModifiedAt = probe.FileModifiedAt;
        file.Hash = Normalize(probe.Hash);
        file.Availability = probe.Availability;
        file.ProbeStatus = MediaFileProbeStatus.Succeeded;
        file.LastProbeAt = DateTimeOffset.UtcNow;
        file.ProbeError = null;
        file.ProbeErrorCode = null;
        file.ProbeEvidenceJson = null;
    }

    private async Task ValidateConfirmedTargetsAsync(DirectMediaImportRequest request, CancellationToken token)
    {
        var expected = request.ExpectedTargets ?? throw new MediaImportCommitException(
            "import.targets-required", "Read and confirm the import target snapshot before saving.");
        var current = await ReadTargetSnapshotAsync(request, token);
        if (!string.Equals(expected.InventoryFingerprint, current.InventoryFingerprint, StringComparison.Ordinal) ||
            expected.LibraryRevision != current.LibraryRevision || expected.PlaylistRevision != current.PlaylistRevision ||
            !expected.Libraries.OrderBy(x => x.Id).SequenceEqual(current.Libraries) ||
            !expected.Media.OrderBy(x => x.Id).SequenceEqual(current.Media) ||
            !expected.MissingExplicitMediaIds.Order().SequenceEqual(current.MissingExplicitMediaIds))
            throw new MediaImportCommitException("import.targets-conflict", "The import targets changed after confirmation.");
    }

    private async Task ValidateImportTargetsAsync(DirectMediaImportRequest request, CancellationToken token)
    {
        if (request.DuplicateResolution == MediaImportDuplicateResolution.Skip) return;
        if (request.LibraryId is { } libraryId)
        {
            var library = await context.MediaLibraries.AsNoTracking().Where(x => x.Id == libraryId)
                .Select(x => new { x.Revision }).SingleOrDefaultAsync(token);
            if (library is null) throw new MediaImportCommitException("library.missing", "The destination library no longer exists.");
            if (request.ExpectedLibraryRevision != library.Revision)
                throw new MediaImportCommitException("library.conflict", "The library changed after import was prepared.");
        }
        if (request.RelatedOwnerItemId is { } ownerId)
        {
            var ownerRevision = await context.MediaItems.AsNoTracking().Where(x => x.Id == ownerId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
            if (ownerRevision is null) throw new MediaImportCommitException("related-video.owner-missing", "The related-video owner no longer exists.");
            if (ownerRevision != request.ExpectedRelatedOwnerRevision)
                throw new MediaImportCommitException("related-video.owner-conflict", "The related-video owner changed after import was prepared.");
        }
        if (request.PlaylistId is { } playlistId)
        {
            var playlistRevision = await context.Playlists.AsNoTracking().Where(x => x.Id == playlistId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
            if (playlistRevision is null) throw new MediaImportCommitException("playlist.missing", "The destination playlist no longer exists.");
            if (playlistRevision != request.ExpectedPlaylistRevision)
                throw new MediaImportCommitException("playlist.conflict", "The playlist changed after import was prepared.");
        }
        if (request.DuplicateResolution is MediaImportDuplicateResolution.UseExisting or MediaImportDuplicateResolution.AttachAsVersion)
        {
            var revision = await context.MediaItems.Where(x => x.Id == request.ExistingMediaItemId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
            if (revision is null) throw new MediaImportCommitException("duplicate.target-missing", "The selected media item no longer exists.");
            if (request.ExpectedItemRevision != revision)
                throw new MediaImportCommitException("duplicate.target-conflict", "The selected media item changed after import was prepared.");
        }
    }

    private static void ApplyAttachmentFacts(MediaFile file, MediaAttachmentFileProbeResult probe, string fullPath)
    {
        file.Path = fullPath;
        
        file.FileName = Path.GetFileName(fullPath);
        file.Extension = Path.GetExtension(fullPath);
        file.FileSize = probe.FileSize;
        file.FileCreatedAt = probe.FileCreatedAt;
        file.FileModifiedAt = probe.FileModifiedAt;
        file.Hash = Normalize(probe.Hash);
        file.Availability = MediaFileAvailability.Unmanaged;
        file.ProbeStatus = MediaFileProbeStatus.Succeeded;
        file.LastProbeAt = DateTimeOffset.UtcNow;
        file.ProbeError = null;
        file.ProbeErrorCode = null;
        file.ProbeEvidenceJson = null;
    }

    private static void AddSyntheticStream(MediaFile file, MediaFileProbeResult probe, MediaItemKind kind)
    {
        if (file.MediaStreams.Count != 0) return;
        if (kind is MediaItemKind.Video or MediaItemKind.Movie or MediaItemKind.TvEpisode or
            MediaItemKind.MusicVideo or MediaItemKind.VideoRecording &&
            (probe.Duration is not null || probe.Width is not null || probe.Height is not null))
        {
            file.MediaStreams.Add(new VideoStreamInfo
            {
                MediaFile = file,
                MediaFileId = file.Id,
                StreamIndex = 0,
                Duration = probe.Duration?.TotalSeconds,
                Width = probe.Width,
                Height = probe.Height
            });
        }
        else if (kind is MediaItemKind.Audio or MediaItemKind.Music or MediaItemKind.AudioBook or
                 MediaItemKind.RadioEpisode or MediaItemKind.AudioRecording && probe.Duration is { } duration)
        {
            file.MediaStreams.Add(new AudioStreamInfo
            {
                MediaFile = file,
                MediaFileId = file.Id,
                StreamIndex = 0,
                Duration = duration.TotalSeconds
            });
        }
    }

    private async Task<TvSeason> ReadSelectedSeasonAsync(Guid seriesId, Guid seasonId, int? number, CancellationToken token)
    {
        var season = await context.TvSeasons.SingleOrDefaultAsync(value => value.Id == seasonId, token)
            ?? throw new MediaImportCommitException("season.missing", "The selected season no longer exists.");
        if (season.Membership?.ParentId != seriesId || season.IndexNumber != number)
            throw new MediaImportCommitException("season.target-conflict", "The selected season belongs to another series or season number.");
        return season;
    }

    private async Task ApplyStructureAsync(
        MediaItem media,
        ImportStructure structure,
        CancellationToken cancellationToken)
    {
        switch (media)
        {
            case Movie movie when structure.HasCollection:
                var movieSeries = await ResolveCollectionAsync<MovieSeries>(structure, cancellationToken);
                movie.SetParentId(movieSeries.Id);
                break;
            case TvEpisode episode:
                var series = await ResolveCollectionAsync<TvSeries>(structure, cancellationToken);
                TvSeason? season;
                if (structure.ExistingSeasonId is { } selectedSeasonId)
                {
                    season = await ReadSelectedSeasonAsync(series.Id, selectedSeasonId, structure.ParentIndexNumber, cancellationToken);
                }
                else
                {
                    var candidates = await context.TvSeasons.Where(value =>
                        (value.Membership == null ? (Guid?)null : value.Membership.ParentId) == series.Id &&
                        value.IndexNumber == structure.ParentIndexNumber).OrderBy(value => value.Id).Take(2).ToListAsync(cancellationToken);
                    if (candidates.Count > 1)
                        throw new MediaImportCommitException("season.target-required", "Select a season identity when multiple seasons have the same number.");
                    season = candidates.SingleOrDefault();
                }
                if (season is null)
                {
                    season = new TvSeason
                    {
                        Name = structure.SeasonName ?? $"Season {structure.ParentIndexNumber}",
                        SortName = structure.SeasonName ?? $"Season {structure.ParentIndexNumber}",
                        Membership =Koukei.Data.Entities.MediaMembership.Create(series.Id),
                        IndexNumber = structure.ParentIndexNumber
                    };
                    context.TvSeasons.Add(season);
                    await context.SaveChangesAsync(cancellationToken);
                }
                episode.SetParentId(season.Id);
                episode.IndexNumber = structure.IndexNumber;
                episode.ParentIndexNumber = structure.ParentIndexNumber;
                episode.EpisodeNumberText = structure.EpisodeNumberText;
                episode.EpisodeType = structure.EpisodeType;
                episode.AirsBeforeSeasonNumber = structure.AirsBeforeSeasonNumber;
                episode.AirsBeforeEpisodeNumber = structure.AirsBeforeEpisodeNumber;
                episode.AirsAfterSeasonNumber = structure.AirsAfterSeasonNumber;
                episode.AirsAfterEpisodeNumber = structure.AirsAfterEpisodeNumber;
                episode.EpisodeType ??= episode.ParentIndexNumber == 0 ? "special" : null;
                EpisodeNumberingRules.Validate(episode);
                break;
            case Music music:
                music.TrackNumber = structure.IndexNumber;
                music.ParentIndexNumber = structure.ParentIndexNumber;
                break;
            case AudioBook audioBook:
                audioBook.VolumeNumber = structure.IndexNumber;
                if (!structure.HasCollection) break;
                var bookSeries = await ResolveCollectionAsync<AudioBookSeries>(structure, cancellationToken);
                audioBook.SetParentId(bookSeries.Id);
                audioBook.VolumeNumber = structure.IndexNumber;
                break;
            case RadioEpisode radioEpisode:
                radioEpisode.SeasonNumber = structure.ParentIndexNumber;
                radioEpisode.EpisodeNumber = structure.IndexNumber;
                if (!structure.HasCollection) break;
                var radio = await ResolveCollectionAsync<Radio>(structure, cancellationToken);
                radioEpisode.SetParentId(radio.Id);
                radioEpisode.SeasonNumber = structure.ParentIndexNumber;
                radioEpisode.EpisodeNumber = structure.IndexNumber;
                break;
        }
        if (structure.ProductionYear is { } year) media.ProductionYear = year;
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<T> ResolveCollectionAsync<T>(ImportStructure selection, CancellationToken token) where T : MediaItem, new()
    {
        if (selection.ExistingCollectionId is { } existingId && selection.NewCollectionDraftId is null)
            return await context.Set<T>().SingleOrDefaultAsync(x => x.Id == existingId, token)
                ?? throw new MediaImportCommitException("collection.missing", "The selected collection no longer exists or has a different type.");
        if (selection.ExistingCollectionId is not null || selection.NewCollectionDraftId is not { } draftId || draftId == Guid.Empty || string.IsNullOrWhiteSpace(selection.CollectionName))
            throw new MediaImportCommitException("collection.required-or-invalid", "Choose an existing collection or create a collection draft.");
        var existing = await context.MediaItems.SingleOrDefaultAsync(x => x.Id == draftId, token);
        if (existing is not null)
            return existing is T target && target.Name == selection.CollectionName ? target
                : throw new MediaImportCommitException("collection.draft-conflict", "The collection draft conflicts with an existing identity.");
        var created = new T { Id = draftId, Name = selection.CollectionName, SortName = selection.CollectionName };
        context.Set<T>().Add(created);
        await context.SaveChangesAsync(token);
        return created;
    }
    private async Task ApplyMusicAlbumAsync(MediaItem item, DirectMediaImportRequest request, CancellationToken token)
    {
        if (item is not Music music) return;
        try
        {
            await MusicAlbumRules.AssignAsync(context, music, request.ExistingAlbumId,
                request.NewAlbumDraftId, request.NewAlbumName, token, request.NewAlbumArtist, request.NewAlbumYear, request.LibraryId);
        }
        catch (InvalidOperationException exception)
        {
            throw new MediaImportCommitException("album.required-or-invalid", exception.Message);
        }
    }

    private static void Validate(DirectMediaImportRequest request)
    {
        if (request.Probe.Media is not { } media || request.Probe.File is null)
        {
            throw new MediaImportCommitException("probe.missing", "请先完成媒体探测。");
        }
        if (!IsPlayable(media.Kind))
        {
            throw new MediaImportCommitException("category.invalid", "所选类别不能导入本地媒体文件。");
        }
        if (string.IsNullOrWhiteSpace(media.Name))
        {
            throw new MediaImportCommitException("title.required", "每个导入项目都需要标题。");
        }
        if (string.IsNullOrWhiteSpace(request.Probe.File.Path))
        {
            throw new MediaImportCommitException("path.required", "导入文件路径不能为空。");
        }
        if (request.ExistingSeasonId is not null && (request.ExistingSeasonId == Guid.Empty || media.Kind != MediaItemKind.TvEpisode))
            throw new MediaImportCommitException("season.target-invalid", "A selected season identity requires a television episode.");
        if (media.Kind == MediaItemKind.TvEpisode &&
            ((request.ExistingCollectionId is null && (request.NewCollectionDraftId is null || string.IsNullOrWhiteSpace(request.CollectionName))) || request.ParentIndexNumber is null or < 0 ||
             (request.IndexNumber is < 0 || request.IndexNumber is null && string.IsNullOrWhiteSpace(request.EpisodeNumberText))))
        {
            throw new MediaImportCommitException("episode.fields-required", "电视剧集需要剧名、季号和集号。");
        }
        if (request.ProductionYear is < 1 or > 9999 || request.IndexNumber is < 0 || request.ParentIndexNumber is < 0)
        {
            throw new MediaImportCommitException("numeric.invalid", "年份或序号无效。");
        }
        if (request.PartIndex is < 0)
        {
            throw new MediaImportCommitException("version.part-index-invalid", "版本分段序号不能小于零。");
        }
        if (request.RelatedOwnerItemId is not null && request.DuplicateResolution == MediaImportDuplicateResolution.AttachAsVersion)
        {
            throw new MediaImportCommitException(
                "related-video.mode-conflict",
                "相关视频和附加版本是不同的导入模式，不能同时选择。");
        }
    }

    private async Task ApplyRelatedVideoAsync(
        MediaItem video,
        Guid ownerItemId,
        MediaRelatedVideoKind kind,
        CancellationToken cancellationToken)
    {
        if (video.Kind is not (MediaItemKind.Video or MediaItemKind.VideoRecording))
        {
            throw new MediaImportCommitException(
                "related-video.target-incompatible",
                "相关视频必须使用普通视频或视频录像类别。");
        }

        var owner = await context.MediaItems
            .SingleOrDefaultAsync(item => item.Id == ownerItemId, cancellationToken)
            ?? throw new MediaImportCommitException("related-video.owner-missing", "选择的电影或季度已不存在。");
        if (owner.Kind is not (MediaItemKind.Movie or MediaItemKind.TvSeason))
        {
            throw new MediaImportCommitException(
                "related-video.owner-incompatible",
                "相关视频只能归属于电影或季度。");
        }
        var existingRelation = await context.MediaRelatedVideos.SingleOrDefaultAsync(
            relation => relation.VideoItemId == video.Id,
            cancellationToken);
        if (existingRelation is not null && existingRelation.OwnerItemId != ownerItemId)
        {
            throw new MediaImportCommitException(
                "related-video.owner-conflict",
                "该视频已经归属于其他电影或季度。");
        }
        if (existingRelation is not null)
        {
            existingRelation.Kind = kind;
            return;
        }

        context.MediaRelatedVideos.Add(new MediaRelatedVideo
        {
            VideoItem = video,
            VideoItemId = video.Id,
            OwnerItem = owner,
            OwnerItemId = owner.Id,
            Kind = kind,
            SortOrder = 0
        });
    }

    private static void ValidateExistingIdentity(MediaItem existing, DirectMediaImportRequest request, MediaItemKind kind)
    {
        var required = request.RequiredPrimaryCategory ?? (request.IsPrimaryCategoryFromMetadata ? null : request.PrimaryCategory);
        var form = request.IsPrimaryCategoryFromMetadata && existing.PrimaryCategoryOrigin == PrimaryCategoryOrigin.User ? null : request.ContentForm ?? kind switch
        {
            MediaItemKind.Movie => "movie", MediaItemKind.TvEpisode => "episode", MediaItemKind.Music => "music_track",
            MediaItemKind.MusicVideo => "music_video", MediaItemKind.AudioBook => "audiobook", MediaItemKind.RadioEpisode => "radio_episode", _ => null
        };
        if (!IsPlayable(existing.Kind) || required is not null && required != existing.PrimaryCategory ||
            form is not null && existing.ContentForm is not null && form != existing.ContentForm)
            throw new MediaImportCommitException("duplicate.category-conflict", "The existing work has a different confirmed content identity.");
    }

    private static bool IsPlayable(MediaItemKind kind) => kind is MediaItemKind.Generic or MediaItemKind.Audio or MediaItemKind.Music or
        MediaItemKind.AudioBook or MediaItemKind.RadioEpisode or MediaItemKind.AudioRecording or
        MediaItemKind.Video or MediaItemKind.Movie or MediaItemKind.TvEpisode or
        MediaItemKind.MusicVideo or MediaItemKind.VideoRecording;

    private static bool IsUniquePathViolation(DbUpdateException exception) =>
        exception.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 } sqlite &&
        (sqlite.Message.Contains("Duplicate absolute file location", StringComparison.Ordinal) ||
         sqlite.Message.Contains("MediaFiles.StorageRootId, MediaFiles.NormalizedRelativePath", StringComparison.Ordinal));

    private static DirectMediaImportCommitResult Failed(MediaImportCommitException exception) => new()
    {
        Status = DirectMediaImportCommitStatus.Failed,
        ErrorCode = exception.Code,
        ErrorMessage = exception.Message
    };

    private async Task AddToPlaylistAsync(Guid playlistId, Guid itemId, long? expectedRevision, CancellationToken cancellationToken)
    {
        if (!await context.Playlists.AnyAsync(playlist => playlist.Id == playlistId, cancellationToken))
        {
            throw new MediaImportCommitException("playlist.missing", "目标播放列表已不存在。");
        }
        if (await context.PlaylistItems.AnyAsync(item => item.PlaylistId == playlistId && item.ItemId == itemId, cancellationToken))
        {
            return;
        }
        var next = (await context.PlaylistItems.Where(item => item.PlaylistId == playlistId)
            .Select(item => (int?)item.SortOrder).MaxAsync(cancellationToken) ?? -1) + 1;
        var now = DateTimeOffset.UtcNow;
        if (await context.Playlists.Where(x => x.Id == playlistId && x.Revision == expectedRevision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Revision, x => x.Revision + 1)
                .SetProperty(x => x.DateLastSaved, now), cancellationToken) != 1)
            throw new MediaImportCommitException("playlist.conflict", "The playlist changed after import was prepared.");
        context.PlaylistItems.Add(new PlaylistItem { PlaylistId = playlistId, ItemId = itemId, SortOrder = next });
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record AttachmentCandidate(MediaAttachmentFileProbeResult Probe, string Path);

    private sealed class ImportStructure
    {
        public ImportStructure(DirectMediaImportRequest request)
        {
            CollectionName = Normalize(request.CollectionName);
            ExistingCollectionId = request.ExistingCollectionId; NewCollectionDraftId = request.NewCollectionDraftId;
            SeasonName = Normalize(request.SeasonName);
            ExistingSeasonId = request.ExistingSeasonId;
            ProductionYear = request.ProductionYear;
            IndexNumber = request.IndexNumber;
            ParentIndexNumber = request.ParentIndexNumber;
            EpisodeNumberText = Normalize(request.EpisodeNumberText);
            EpisodeType = Normalize(request.EpisodeType);
            AirsBeforeSeasonNumber = request.AirsBeforeSeasonNumber;
            AirsBeforeEpisodeNumber = request.AirsBeforeEpisodeNumber;
            AirsAfterSeasonNumber = request.AirsAfterSeasonNumber;
            AirsAfterEpisodeNumber = request.AirsAfterEpisodeNumber;
        }

        public bool HasCollection => ExistingCollectionId is not null || NewCollectionDraftId is not null || !string.IsNullOrWhiteSpace(CollectionName);
        public string? CollectionName { get; }
        public Guid? ExistingCollectionId { get; }
        public Guid? NewCollectionDraftId { get; }
        public string? SeasonName { get; }
        public Guid? ExistingSeasonId { get; }
        public int? ProductionYear { get; }
        public int? IndexNumber { get; }
        public int? ParentIndexNumber { get; }
        public string? EpisodeNumberText { get; }
        public string? EpisodeType { get; }
        public int? AirsBeforeSeasonNumber { get; }
        public int? AirsBeforeEpisodeNumber { get; }
        public int? AirsAfterSeasonNumber { get; }
        public int? AirsAfterEpisodeNumber { get; }
    }
}

internal sealed class MediaImportCommitException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

