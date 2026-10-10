using Koukei.Metadata.Merging;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class MetadataMergePlannerTests
{
    [Fact]
    public void FillMissing_DoesNotOverwriteExistingValues()
    {
        var current = Document("existing", MetadataSourceKind.User, (MetadataField.Name, "Manual title"));
        var incoming = Document("tmdb", MetadataSourceKind.RemoteProvider, (MetadataField.Name, "Remote title"))
            .WithExternalId("tmdb", "123");

        var plan = new MetadataMergePlanner().Plan(
            current,
            [incoming],
            new MetadataMergeOptions(MetadataApplyMode.FillMissing));

        var change = Assert.Single(plan.FieldChanges);
        Assert.Equal(MetadataMergeDisposition.ExistingValuePresent, change.Disposition);
        Assert.False(change.WillApply);
    }

    [Fact]
    public void UpdateIdentified_RequiresMatchingExternalIdAndHonorsLocks()
    {
        var current = Document("database", MetadataSourceKind.RemoteProvider,
                (MetadataField.Name, "Old"),
                (MetadataField.Overview, "Old overview"))
            .WithExternalId("tmdb", "123");
        var incoming = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.RemoteProvider, "tmdb", "123"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("New"),
                [MetadataField.Overview] = MetadataValue.Provided("New overview")
            },
            new Dictionary<string, string> { ["tmdb"] = "123" });

        var plan = new MetadataMergePlanner().Plan(
            current,
            [incoming],
            new MetadataMergeOptions(
                MetadataApplyMode.UpdateIdentified,
                LockedFields: new HashSet<MetadataField> { MetadataField.Name }));

        Assert.Equal(MetadataMergeDisposition.Locked,
            plan.FieldChanges.Single(change => change.Field == MetadataField.Name).Disposition);
        Assert.Equal(MetadataMergeDisposition.Apply,
            plan.FieldChanges.Single(change => change.Field == MetadataField.Overview).Disposition);
    }

    [Fact]
    public void UpdateIdentified_RejectsDifferentIdentity()
    {
        var current = Document("database", MetadataSourceKind.RemoteProvider, (MetadataField.Name, "Old"))
            .WithExternalId("tmdb", "123");
        var incoming = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.RemoteProvider, "tmdb", "999"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("Wrong movie")
            },
            new Dictionary<string, string> { ["tmdb"] = "999" });

        var plan = new MetadataMergePlanner().Plan(
            current,
            [incoming],
            new MetadataMergeOptions(MetadataApplyMode.UpdateIdentified));

        Assert.Equal(MetadataMergeDisposition.IdentityMismatch, Assert.Single(plan.FieldChanges).Disposition);
        Assert.DoesNotContain(plan.ExternalIdChanges, change => change.WillApply);
    }

    [Fact]
    public void Replace_RequiresConfirmationAndExplicitClearPermission()
    {
        var current = Document("database", MetadataSourceKind.User, (MetadataField.Overview, "Keep me"));
        var incoming = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.LocalNfo, "nfo"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Overview] = MetadataValue.Empty()
            });
        var planner = new MetadataMergePlanner();

        var unconfirmed = planner.Plan(
            current, [incoming],
            new MetadataMergeOptions(MetadataApplyMode.ReplaceWithConfirmation, AllowExplicitClears: true));
        Assert.Equal(MetadataMergeDisposition.ConfirmationRequired, Assert.Single(unconfirmed.FieldChanges).Disposition);

        var blocked = planner.Plan(
            current,
            [incoming],
            new MetadataMergeOptions(
                MetadataApplyMode.ReplaceWithConfirmation,
                ConfirmedFields: new HashSet<MetadataField> { MetadataField.Overview }));
        Assert.Equal(MetadataMergeDisposition.ExplicitClearBlocked, Assert.Single(blocked.FieldChanges).Disposition);

        var allowed = planner.Plan(
            current,
            [incoming],
            new MetadataMergeOptions(
                MetadataApplyMode.ReplaceWithConfirmation,
                ConfirmedFields: new HashSet<MetadataField> { MetadataField.Overview },
                AllowExplicitClears: true));
        Assert.Equal(MetadataMergeDisposition.Apply, Assert.Single(allowed.FieldChanges).Disposition);
    }

    [Fact]
    public void HigherPriorityLocalNfoWinsOverRemoteProvider()
    {
        var current = Document("database", MetadataSourceKind.FilenameFallback);
        var remote = Document("tmdb", MetadataSourceKind.RemoteProvider, (MetadataField.Name, "Remote"));
        var nfo = Document("nfo", MetadataSourceKind.LocalNfo, (MetadataField.Name, "Local"));

        var plan = new MetadataMergePlanner().Plan(
            current,
            [remote, nfo],
            new MetadataMergeOptions(MetadataApplyMode.FillMissing));

        var change = Assert.Single(plan.FieldChanges);
        Assert.Equal("Local", change.ProposedValue.Get<string>());
        Assert.Equal(MetadataMergeDisposition.Apply, change.Disposition);
    }

    [Fact]
    public void FillMissing_MaterializesApprovedFieldsAndIdentifiers()
    {
        var current = Document("database", MetadataSourceKind.FilenameFallback);
        var incoming = Document("tmdb", MetadataSourceKind.RemoteProvider,
                (MetadataField.Name, "Remote title"))
            .WithExternalId("tmdb", "123");

        var plan = new MetadataMergePlanner().Plan(
            current,
            [incoming],
            new MetadataMergeOptions(MetadataApplyMode.FillMissing));
        var source = new MetadataSource(MetadataSourceKind.RemoteProvider, "merged");

        var result = plan.Materialize(source);

        Assert.True(plan.HasChanges);
        Assert.Equal("Remote title", result[MetadataField.Name].Get<string>());
        Assert.Equal("123", result.ExternalIds["TMDB"]);
        Assert.Same(source, result.Source);
        Assert.False(current[MetadataField.Name].IsProvided);
        Assert.Empty(current.ExternalIds);
    }

    [Fact]
    public void ExistingHigherPriorityProvenance_IsPreservedOutsideConfirmedReplacement()
    {
        var current = Document("database", MetadataSourceKind.User, (MetadataField.Name, "Manual")).WithExternalId("tmdb", "123");
        var incoming = Document("tmdb", MetadataSourceKind.RemoteProvider, (MetadataField.Name, "Remote")).WithExternalId("tmdb", "123");
        var provenance = new Dictionary<MetadataField, MetadataFieldProvenance>
        {
            [MetadataField.Name] = new(
                MetadataField.Name,
                new MetadataSource(MetadataSourceKind.User, "user"),
                DateTimeOffset.UtcNow)
        };

        var plan = new MetadataMergePlanner().Plan(
            current,
            [incoming],
            new MetadataMergeOptions(MetadataApplyMode.UpdateIdentified),
            provenance);

        Assert.Equal(
            MetadataMergeDisposition.ExistingSourceHasPriority,
            Assert.Single(plan.FieldChanges).Disposition);
        var confirmed = new MetadataMergePlanner().Plan(current, [incoming],
            new MetadataMergeOptions(MetadataApplyMode.ReplaceWithConfirmation,
                ConfirmedFields: new HashSet<MetadataField> { MetadataField.Name }), provenance);
        Assert.Equal(MetadataMergeDisposition.Apply, Assert.Single(confirmed.FieldChanges).Disposition);
    }

    [Fact]
    public void DifferentMediaKind_IsReportedAndCannotBeMaterialized()
    {
        var current = Document("database", MetadataSourceKind.FilenameFallback);
        var incoming = new MetadataDocument(
            MetadataMediaKind.TvSeries,
            new MetadataSource(MetadataSourceKind.LocalNfo, "nfo"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("Wrong kind")
            });

        var plan = new MetadataMergePlanner().Plan(
            current,
            [incoming],
            new MetadataMergeOptions(MetadataApplyMode.FillMissing));

        Assert.False(plan.HasChanges);
        Assert.Equal(MetadataMergeDisposition.MediaKindMismatch, Assert.Single(plan.FieldChanges).Disposition);
        Assert.False(plan.Materialize(current.Source)[MetadataField.Name].IsProvided);
    }

    private static MetadataDocument Document(
        string sourceKey,
        MetadataSourceKind sourceKind,
        params (MetadataField Field, object? Value)[] values)
    {
        return new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(sourceKind, sourceKey),
            values.ToDictionary(value => value.Field, value => MetadataValue.Provided(value.Value)));
    }
}
