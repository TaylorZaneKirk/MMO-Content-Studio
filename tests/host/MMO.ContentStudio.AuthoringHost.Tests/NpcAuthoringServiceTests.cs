using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MMO.ContentStudio.AuthoringHost.Configuration;
using MMO.ContentStudio.AuthoringHost.Contracts;
using MMO.ContentStudio.AuthoringHost.Persistence;
using MMO.ContentStudio.AuthoringHost.Services;
using Xunit;

namespace MMO.ContentStudio.AuthoringHost.Tests;

public sealed class NpcAuthoringServiceTests : IDisposable
{
    [Fact]
    public async Task LoadPersistedCompositeNpcIncludesRiggedPresentation()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record("test_npc", "Test NPC", "Published") with
        {
            VisualTexturePath = "res://assets/actors/npcs/Chars_139_200-F2-S.png",
            SourceWidth = 184,
            SourceHeight = 180,
            VisualMode = ActorVisualModes.CompositeRig,
            CompositeVisual = new RiggedSpriteVisualDescriptor(
                1,
                "humanoid_v1",
                null,
                "actor_pose",
                null,
                null,
                new Dictionary<string, string> { ["right_hand"] = "inventory_154_axe" })
        });
        var service = CreateService(repository, assetsRoot: FindProjectClientAssetsRoot());

        var loaded = await service.LoadAsync("test_npc", TestContext.Current.CancellationToken);

        AssertSucceeded(loaded);
        var preview = Assert.IsType<RiggedSpritePreviewDefinition>(loaded.Value!.RiggedSpritePreview);
        Assert.EndsWith("actors/npcs/Chars_138_200-F1-S.png", preview.BaseFilePath.Replace('\\', '/'), StringComparison.Ordinal);
        Assert.Equal("S", preview.Direction);
        Assert.Equal(1, preview.Frame);
        Assert.Equal("inventory_154_axe", Assert.Single(preview.Cosmetics).ItemId);
    }

    [Fact]
    public async Task LoadOptionsIncludesRiggedSpriteAppearanceWhenCanonicalRigDataIsAvailable()
    {
        var result = await CreateService(
            new InMemoryNpcRepository(),
            assetsRoot: FindProjectClientAssetsRoot()).LoadOptionsAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Value!.ActorAppearance);
        Assert.Contains(result.Value.ActorAppearance!.VisualModes, mode => mode.Id == "composite_rig");
        Assert.Contains(result.Value.ActorAppearance.Rigs, rig => rig.RigId == "humanoid_v1");
    }

    private const string NpcId = "test_npc";
    private readonly string _root;
    private readonly string _assetRoot;

    public NpcAuthoringServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"npc-service-{Guid.NewGuid():N}");
        _assetRoot = Path.Combine(_root, "prototype", "client", "assets");
        Directory.CreateDirectory(Path.Combine(_assetRoot, "actors", "npcs"));
        Directory.CreateDirectory(Path.Combine(_assetRoot, "actors", "appearance", "data", "rigs"));
        Directory.CreateDirectory(Path.Combine(_assetRoot, "actors", "appearance", "data", "rig_calibrations"));
        Directory.CreateDirectory(Path.Combine(_assetRoot, "actors", "appearance", "data", "equipped_visuals"));
        Directory.CreateDirectory(Path.Combine(_root, "prototype", "shared", "dialogues"));
        WritePng(Path.Combine(_assetRoot, "actors", "npcs", "test_npc.png"), 32, 32);
        File.WriteAllText(
            Path.Combine(_root, "prototype", "shared", "dialogues", "catalog.json"),
            """
            { "schema_version": 1, "dialogues": [ { "dialogue_id": "test_npc_greeting" } ] }
            """);
        File.WriteAllText(
            Path.Combine(_assetRoot, "actors", "appearance", "data", "rigs", "catalog_v1.json"),
            """
            { "schema_version": 1, "rigs": [ { "schema_version": 1, "rig_id": "humanoid_v1", "layers": { "right_hand": { "binding_type": "socket", "default_render_plane": "front", "z_index_by_direction": { "N": 1, "E": 1, "S": 1, "W": 1 } } }, "sockets": {} } ] }
            """);
        File.WriteAllText(
            Path.Combine(_assetRoot, "actors", "appearance", "data", "rig_calibrations", "catalog_v1.json"),
            """
            { "schema_version": 1, "calibrations": [] }
            """);
        File.WriteAllText(
            Path.Combine(_assetRoot, "actors", "appearance", "data", "equipped_visuals", "published_catalog_v1.json"),
            """
            { "schema_version": 1, "equipped_visuals": [ { "item_id": "inventory_154_axe", "rig_id": "humanoid_v1", "binding_type": "socket", "render_layer_id": "right_hand" } ] }
            """);
    }

    [Fact]
    public async Task OptionsExposeDialogueReferencesAndHonestCapabilities()
    {
        var service = CreateService(new InMemoryNpcRepository());

        var result = await service.LoadOptionsAsync(TestContext.Current.CancellationToken);

        AssertSucceeded(result);
        Assert.Contains(result.Value!.DialogueReferences, reference => reference.Id == "test_npc_greeting");
        Assert.True(result.Value.CanValidateDialogueReferences);
        Assert.True(result.Value.Capabilities.SupportsCompleteDialogueReferenceValidation);
        Assert.True(result.Value.Capabilities.SupportsRuntimeNpcCatalog);
        Assert.False(result.Value.Capabilities.SupportsMultipleInteractions);
        Assert.False(result.Value.Capabilities.SupportsQuestAuthoring);
    }

    [Fact]
    public async Task CatalogFilteringOrderingAndLoadUseCompleteAggregate()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record("z_npc", "Zulu", "Draft"));
        repository.Put(Record("a_npc", "Alpha", "Published"));
        var service = CreateService(repository);

        var list = await service.ListAsync("npc", TestContext.Current.CancellationToken);
        var loaded = await service.LoadAsync("a_npc", TestContext.Current.CancellationToken);

        AssertSucceeded(list);
        Assert.Equal(["a_npc", "z_npc"], list.Value!.Items.Select(item => item.NpcDefinitionId));
        AssertSucceeded(loaded);
        Assert.Equal("test_npc_greeting", loaded.Value!.DefaultDialogueId);
        Assert.Equal("notes", loaded.Value.Notes);
        Assert.Null(loaded.Value.RiggedSpritePreview);
    }

    [Fact]
    public async Task NewSaveAndExistingSaveAdvanceRootTimestamp()
    {
        var repository = new InMemoryNpcRepository();
        var service = CreateService(repository);

        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(null), "save_draft"),
            TestContext.Current.CancellationToken);
        var created = await service.SaveDraftAsync(
            NpcId,
            ValidSaveRequest(null) with { PreviewSignature = preview.Value!.PreviewSignature },
            TestContext.Current.CancellationToken);
        var createdAt = created.Value!.Npc.UpdatedAtUtc;

        var previewUpdate = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(createdAt) with { DisplayName = "Renamed NPC" }, "save_draft"),
            TestContext.Current.CancellationToken);
        var updated = await service.SaveDraftAsync(
            NpcId,
            ValidSaveRequest(createdAt) with
            {
                DisplayName = "Renamed NPC",
                PreviewSignature = previewUpdate.Value!.PreviewSignature
            },
            TestContext.Current.CancellationToken);

        AssertSucceeded(created);
        AssertSucceeded(updated);
        Assert.Equal("Renamed NPC", updated.Value!.Npc.DisplayName);
        Assert.True(updated.Value.Npc.UpdatedAtUtc > createdAt);
        Assert.Equal(ActorVisualModes.FlatSprite, updated.Value.Npc.VisualMode);
        Assert.Null(updated.Value.Npc.CompositeVisual);
    }

    [Fact]
    public async Task CompositeRigSavePreviewAndReloadRoundTripUsesCanonicalDescriptor()
    {
        var repository = new InMemoryNpcRepository();
        var service = CreateService(repository);
        var descriptor = new RiggedSpriteVisualDescriptor(
            9,
            " humanoid_v1 ",
            null,
            " ACTOR_POSE ",
            "S",
            4,
            new Dictionary<string, string> { ["right_hand"] = " inventory_154_axe " });
        var request = ValidSaveRequest(null) with
        {
            VisualMode = " COMPOSITE_RIG ",
            CompositeVisual = descriptor
        };

        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(request, "save_draft"),
            TestContext.Current.CancellationToken);
        AssertSucceeded(preview);

        var saved = await service.SaveDraftAsync(
            NpcId,
            request with { PreviewSignature = preview.Value!.PreviewSignature },
            TestContext.Current.CancellationToken);
        var reloaded = await service.LoadAsync(NpcId, TestContext.Current.CancellationToken);

        AssertSucceeded(saved);
        AssertSucceeded(reloaded);
        Assert.Equal(ActorVisualModes.CompositeRig, reloaded.Value!.VisualMode);
        Assert.True(RiggedSpriteVisualDescriptorNormalizer.Equivalent(
            saved.Value!.Npc.CompositeVisual,
            reloaded.Value.CompositeVisual));
        Assert.Equal("actor_pose", reloaded.Value.CompositeVisual!.PosePolicy);
        Assert.Null(reloaded.Value.CompositeVisual.FixedDirection);
        Assert.Null(reloaded.Value.CompositeVisual.FixedFrame);
        Assert.Equal("inventory_154_axe", reloaded.Value.CompositeVisual.CosmeticItemIds["right_hand"]);
    }

    [Fact]
    public async Task StaleSaveAndSignatureMismatchFail()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Draft"));
        var service = CreateService(repository);
        var stale = repository.Records[NpcId].UpdatedAtUtc.AddMinutes(-1);

        var staleResult = await service.SaveDraftAsync(
            NpcId,
            ValidSaveRequest(stale) with { PreviewSignature = "wrong" },
            TestContext.Current.CancellationToken);
        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(repository.Records[NpcId].UpdatedAtUtc), "save_draft"),
            TestContext.Current.CancellationToken);
        var mismatch = await service.SaveDraftAsync(
            NpcId,
            ValidSaveRequest(repository.Records[NpcId].UpdatedAtUtc) with
            {
                DisplayName = "Edited",
                PreviewSignature = preview.Value!.PreviewSignature
            },
            TestContext.Current.CancellationToken);

        Assert.False(staleResult.Succeeded);
        Assert.Contains(staleResult.Errors, error => error.Code == "npc_preview_mismatch");
        Assert.False(mismatch.Succeeded);
        Assert.Contains(mismatch.Errors, error => error.Code == "npc_preview_mismatch");
    }

    [Fact]
    public async Task PublishUsesSavedAggregateAndRejectsUnsavedPreviewChanges()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Draft"));
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var unsavedPreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected) with { DisplayName = "Unsaved" }, "publish"),
            TestContext.Current.CancellationToken);
        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "publish"),
            TestContext.Current.CancellationToken);
        var publish = await service.PublishAsync(
            NpcId,
            new NpcPublicationRequest(expected, preview.Value!.PreviewSignature),
            TestContext.Current.CancellationToken);

        AssertSucceeded(unsavedPreview);
        Assert.Contains(unsavedPreview.Value!.Messages, message => message.Code == "unsaved_npc_changes");
        AssertSucceeded(publish);
        Assert.Equal("Published", publish.Value!.Npc.PublicationState);
    }

    [Fact]
    public async Task PublishTriggersRuntimeCatalogRefresh()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Draft"));
        var publisher = new TestRuntimeCatalogPublisher();
        var service = CreateService(repository, publisher);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var savePreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "save_draft"),
            TestContext.Current.CancellationToken);
        await service.SaveDraftAsync(
            NpcId,
            ValidSaveRequest(expected) with
            {
                DisplayName = "Saved NPC",
                PreviewSignature = savePreview.Value!.PreviewSignature
            },
            TestContext.Current.CancellationToken);
        Assert.Empty(publisher.PublishScopes);

        var publishPreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(repository.Records[NpcId].UpdatedAtUtc), "publish"),
            TestContext.Current.CancellationToken);
        var publish = await service.PublishAsync(
            NpcId,
            new NpcPublicationRequest(repository.Records[NpcId].UpdatedAtUtc, publishPreview.Value!.PreviewSignature),
            TestContext.Current.CancellationToken);

        AssertSucceeded(publish);
        Assert.Equal([RuntimeCatalogPublicationScope.Npc], publisher.PublishScopes);
    }

    [Fact]
    public async Task DisableAndDeleteAreBlockedByKnownReferences()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Published"));
        repository.ReferenceSummaries[NpcId] = new NpcReferenceSummaryRecord(
            NpcId,
            1,
            ["generated/starter_region/chunks/0_0.json"],
            true);
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var disablePreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "disable"),
            TestContext.Current.CancellationToken);
        var disable = await service.DisableAsync(
            NpcId,
            new NpcPublicationRequest(expected, disablePreview.Value!.PreviewSignature),
            TestContext.Current.CancellationToken);

        repository.Put(repository.Records[NpcId] with { PublicationState = "Disabled" });
        expected = repository.Records[NpcId].UpdatedAtUtc;
        var deletePreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "delete"),
            TestContext.Current.CancellationToken);
        var delete = await service.DeleteAsync(
            NpcId,
            new NpcDeleteRequest(expected, deletePreview.Value!.PreviewSignature),
            TestContext.Current.CancellationToken);

        Assert.False(disable.Succeeded);
        Assert.Contains(disable.Errors, error => error.Code == "npc_disable_blocked_by_reference");
        Assert.False(delete.Succeeded);
        Assert.Contains(delete.Errors, error => error.Code == "npc_delete_blocked_by_reference");
    }

    [Fact]
    public async Task ReferenceSummaryMergesDatabaseGeneratedAndTiledSources()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Published"));
        repository.ReferenceSummaries[NpcId] = new NpcReferenceSummaryRecord(
            NpcId,
            1,
            ["database:world_region_chunks:starter_region:0_0:npc_test_001"],
            true);
        WriteGeneratedNpcReference("starter_region/chunks/chunk_0_0.json", "npc_test_001", NpcId);
        WriteTiledJsonNpcReference("regions/starter_region.tmj", "npc_test_002", NpcId);
        WriteTiledXmlNpcReference("regions/starter_region.tmx", "npc_test_003", NpcId);
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "disable"),
            TestContext.Current.CancellationToken);

        AssertSucceeded(preview);
        Assert.Equal(4, preview.Value!.ReferenceSummary.KnownReferenceCount);
        Assert.True(preview.Value.ReferenceSummary.ReferenceCheckComplete);
        Assert.Contains(
            "database:world_region_chunks:starter_region:0_0:npc_test_001",
            preview.Value.ReferenceSummary.ReferenceSources);
        Assert.Contains(
            "generated:shared/maps/generated/starter_region/chunks/chunk_0_0.json:npc_test_001",
            preview.Value.ReferenceSummary.ReferenceSources);
        Assert.Contains(
            "tiled:shared/maps/tiled/regions/starter_region.tmj:npc_test_002",
            preview.Value.ReferenceSummary.ReferenceSources);
        Assert.Contains(
            "tiled:shared/maps/tiled/regions/starter_region.tmx:npc_test_003",
            preview.Value.ReferenceSummary.ReferenceSources);
        Assert.Contains(preview.Value.Messages, message => message.Code == "npc_disable_blocked_by_reference");
    }

    [Fact]
    public async Task ReferenceSummaryDeduplicatesSources()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Published"));
        repository.ReferenceSummaries[NpcId] = new NpcReferenceSummaryRecord(
            NpcId,
            2,
            [
                "database:world_region_chunks:starter_region:0_0:npc_test_001",
                "database:world_region_chunks:starter_region:0_0:npc_test_001"
            ],
            true);
        WriteGeneratedNpcReference("starter_region/chunks/chunk_0_0.json", "npc_test_001", NpcId);
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "disable"),
            TestContext.Current.CancellationToken);

        AssertSucceeded(preview);
        Assert.Equal(2, preview.Value!.ReferenceSummary.KnownReferenceCount);
        Assert.Equal(preview.Value.ReferenceSummary.ReferenceSources.Distinct(StringComparer.Ordinal).Count(), preview.Value.ReferenceSummary.ReferenceSources.Count);
    }

    [Fact]
    public async Task ReferenceSummaryReportsUnavailableFileRoots()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Disabled"));
        repository.ReferenceSummaries[NpcId] = new NpcReferenceSummaryRecord(NpcId, 0, [], true);
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "delete"),
            TestContext.Current.CancellationToken);

        AssertSucceeded(preview);
        Assert.False(preview.Value!.ReferenceSummary.ReferenceCheckComplete);
        Assert.Contains(preview.Value.ReferenceSummary.ReferenceSources, source => source.StartsWith("unavailable:generated:", StringComparison.Ordinal));
        Assert.Contains(preview.Value.ReferenceSummary.ReferenceSources, source => source.StartsWith("unavailable:tiled:", StringComparison.Ordinal));
        Assert.Contains(preview.Value.Messages, message => message.Code == "npc_reference_check_incomplete");
    }

    [Theory]
    [InlineData("disable", "Published")]
    [InlineData("delete", "Disabled")]
    public async Task MalformedTiledReferencesBlockMutationEvenAfterCleanPreview(string operation, string state)
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", state));
        repository.ReferenceSummaries[NpcId] = new NpcReferenceSummaryRecord(NpcId, 0, [], true);
        Directory.CreateDirectory(Path.Combine(_root, "prototype", "shared", "maps", "generated"));
        WriteTiledJsonNpcReference("other.tmj", "other", NpcId, "", "Unrelated");
        WriteTiledXmlNpcReference("other.tmx", "other", NpcId, "", "Unrelated");
        WriteTiledJsonNpcReference("different.tmj", "different", "other_npc", "");
        WriteTiledXmlNpcReference("different.tmx", "different", "other_npc", "");
        var service = CreateService(repository);
        var original = repository.Records[NpcId];
        var expected = original.UpdatedAtUtc;
        var request = ToPreviewRequest(ValidSaveRequest(expected), operation);
        var token = TestContext.Current.CancellationToken;
        var clean = await service.PreviewAsync(NpcId, request, token);
        AssertSucceeded(clean);
        Assert.True(clean.Value!.ReferenceSummary.ReferenceCheckComplete);
        Assert.Empty(clean.Value.ReferenceSummary.ReferenceSources);

        WriteTiledJsonNpcReference("bad.tmj", "broken", NpcId, "");
        WriteTiledXmlNpcReference("bad.tmx", "broken", NpcId, "");
        var preview = await service.PreviewAsync(NpcId, request, token);
        AssertSucceeded(preview);
        var summary = preview.Value!.ReferenceSummary;
        Assert.False(summary.ReferenceCheckComplete);
        Assert.Equal(0, summary.KnownReferenceCount);
        Assert.Equal(2, summary.ReferenceSources.Count);
        foreach (var file in new[] { "bad.tmj", "bad.tmx" })
        {
            Assert.Contains(summary.ReferenceSources, source =>
                source.Contains($"{file}: NPC Spawns object 1 'broken'") && source.Contains("NpcSpawn"));
        }

        var errors = operation == "disable"
            ? (await service.DisableAsync(NpcId, new NpcPublicationRequest(expected, clean.Value.PreviewSignature), token)).Errors
            : (await service.DeleteAsync(NpcId, new NpcDeleteRequest(expected, clean.Value.PreviewSignature), token)).Errors;
        Assert.Contains(errors, error => error.Code == "npc_reference_check_incomplete" &&
            error.Severity == ValidationSeverity.Error);
        Assert.Equal(original, repository.Records[NpcId]);

        WriteTiledJsonNpcReference("valid.tmj", "farmer", NpcId);
        WriteTiledXmlNpcReference("valid.tmx", "farmer", NpcId);
        var mixed = await service.PreviewAsync(NpcId, request, token);
        AssertSucceeded(mixed);
        Assert.Equal(2, mixed.Value!.ReferenceSummary.KnownReferenceCount);
        Assert.False(mixed.Value.ReferenceSummary.ReferenceCheckComplete);
        Assert.Contains(mixed.Value.Messages, message => message.Code == $"npc_{operation}_blocked_by_reference");
        Assert.Contains(mixed.Value.Messages, message => message.Code == "npc_reference_check_incomplete");
    }

    [Fact]
    public async Task DeleteRequiresDisabledAndThenRemovesAggregate()
    {
        var repository = new InMemoryNpcRepository();
        repository.Put(Record(NpcId, "Test NPC", "Draft"));
        repository.ReferenceSummaries[NpcId] = new NpcReferenceSummaryRecord(NpcId, 0, [], true);
        Directory.CreateDirectory(Path.Combine(_root, "prototype", "shared", "maps", "generated"));
        Directory.CreateDirectory(Path.Combine(_root, "prototype", "shared", "maps", "tiled"));
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;

        var draftPreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "delete"),
            TestContext.Current.CancellationToken);
        var draftDelete = await service.DeleteAsync(
            NpcId,
            new NpcDeleteRequest(expected, draftPreview.Value!.PreviewSignature),
            TestContext.Current.CancellationToken);

        repository.Put(repository.Records[NpcId] with { PublicationState = "Disabled" });
        expected = repository.Records[NpcId].UpdatedAtUtc;
        var disabledPreview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected), "delete"),
            TestContext.Current.CancellationToken);
        var disabledDelete = await service.DeleteAsync(
            NpcId,
            new NpcDeleteRequest(expected, disabledPreview.Value!.PreviewSignature),
            TestContext.Current.CancellationToken);

        Assert.False(draftDelete.Succeeded);
        Assert.Contains(draftDelete.Errors, error => error.Code == "npc_delete_requires_disabled");
        AssertSucceeded(disabledDelete);
        Assert.False(repository.Records.ContainsKey(NpcId));
    }

    [Fact]
    public async Task ReloadVerificationFailureReturnsStructuredError()
    {
        var repository = new InMemoryNpcRepository { CorruptNextReloadAfterSave = true };
        repository.Put(Record(NpcId, "Test NPC", "Draft"));
        var service = CreateService(repository);
        var expected = repository.Records[NpcId].UpdatedAtUtc;
        var preview = await service.PreviewAsync(
            NpcId,
            ToPreviewRequest(ValidSaveRequest(expected) with { DisplayName = "Edited" }, "save_draft"),
            TestContext.Current.CancellationToken);

        var result = await service.SaveDraftAsync(
            NpcId,
            ValidSaveRequest(expected) with
            {
                DisplayName = "Edited",
                PreviewSignature = preview.Value!.PreviewSignature
            },
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, error => error.Code == "npc_reload_verification_failed");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private NpcAuthoringService CreateService(
        InMemoryNpcRepository repository,
        IRuntimeCatalogPublisher? runtimeCatalogPublisher = null,
        string? assetsRoot = null)
    {
        var options = Options.Create(new AssetRootsOptions
        {
            Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["game_client_assets"] = assetsRoot ?? _assetRoot
            }
        });
        var assetService = new ItemAssetService(options);
        var dialogueProvider = new NpcDialogueReferenceProvider(options);
        var actorAppearanceCatalogService = new ActorAppearanceCatalogService(options);
        return new NpcAuthoringService(
            repository,
            new NpcDefinitionValidator(
                assetService,
                dialogueProvider,
                actorAppearanceCatalogService),
            new NpcAuthoringRegistry(),
            dialogueProvider,
            assetService,
            actorAppearanceCatalogService,
            new RiggedSpritePreviewResolver(actorAppearanceCatalogService, assetService),
            NullLogger<NpcAuthoringService>.Instance,
            runtimeCatalogPublisher);
    }

    private static string FindProjectClientAssetsRoot()
    {
        for (var current = new DirectoryInfo(Directory.GetCurrentDirectory()); current is not null; current = current.Parent)
        {
            var assetsRoot = Path.Combine(current.FullName, "prototype", "client", "assets");
            if (Directory.Exists(assetsRoot))
            {
                return assetsRoot;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the MMO Project client assets directory.");
    }

    private sealed class TestRuntimeCatalogPublisher : IRuntimeCatalogPublisher
    {
        public List<RuntimeCatalogPublicationScope> PublishScopes { get; } = [];

        public Task<IReadOnlyList<ApiError>> PublishCatalogsAsync(
            RuntimeCatalogPublicationScope scope,
            CancellationToken cancellationToken)
        {
            PublishScopes.Add(scope);
            return Task.FromResult<IReadOnlyList<ApiError>>([]);
        }
    }

    private static SaveNpcDraftRequest ValidSaveRequest(DateTimeOffset? expected) => new(
        "Test NPC",
        "res://assets/actors/npcs/test_npc.png",
        32,
        32,
        0,
        0,
        0.25,
        1,
        1,
        "static",
        0,
        600,
        0.15,
        true,
        1,
        "talk",
        "test_npc_greeting",
        "notes",
        expected,
        null);

    private static PreviewNpcRequest ToPreviewRequest(SaveNpcDraftRequest request, string operation) => new(
        request.DisplayName,
        request.VisualTexturePath,
        request.SourceWidth,
        request.SourceHeight,
        request.VisualAnchorOffsetX,
        request.VisualAnchorOffsetY,
        request.VisualRenderScale,
        request.FootprintWidthTiles,
        request.FootprintHeightTiles,
        request.MovementBehavior,
        request.WanderRadiusTiles,
        request.TickIntervalMs,
        request.IdleChance,
        request.InteractionEnabled,
        request.InteractionRangeTiles,
        request.DefaultInteraction,
        request.DefaultDialogueId,
            request.Notes,
            request.ExpectedUpdatedAtUtc,
            operation,
            request.VisualMode,
            request.CompositeVisual);

    private static NpcDefinitionRecord Record(
        string npcDefinitionId,
        string displayName,
        string publicationState) =>
        new(
            npcDefinitionId,
            displayName,
            publicationState,
            "res://assets/actors/npcs/test_npc.png",
            32,
            32,
            0,
            0,
            0.25,
            1,
            1,
            "static",
            0,
            600,
            0.15,
            true,
            1,
            "talk",
            "test_npc_greeting",
            "notes",
            new DateTimeOffset(2026, 8, 4, 12, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 4, 12, 0, 0, TimeSpan.Zero));

    private static void AssertSucceeded<T>(AuthoringOperationResult<T> result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Code)));

    private static void WritePng(string path, int width, int height)
    {
        Span<byte> header =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D,
            0x49, 0x48, 0x44, 0x52,
            (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width,
            (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height
        ];
        File.WriteAllBytes(path, header.ToArray());
    }

    private void WriteGeneratedNpcReference(string relativePath, string spawnName, string npcDefinitionId)
    {
        var path = Path.Combine(_root, "prototype", "shared", "maps", "generated", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            $$"""
            {
              "npc_spawns": [
                {
                  "object_name": "{{spawnName}}",
                  "npc_definition_id": "{{npcDefinitionId}}"
                }
              ]
            }
            """);
    }

    private void WriteTiledJsonNpcReference(string relativePath, string spawnName, string npcDefinitionId,
        string objectType = "NpcSpawn", string layerName = "NPC Spawns")
    {
        var path = Path.Combine(_root, "prototype", "shared", "maps", "tiled", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            $$"""
            {
              "layers": [
                {
                  "name": "{{layerName}}",
                  "type": "objectgroup",
                  "objects": [
                    {
                      "name": "{{spawnName}}",
                      "id": 1,
                      "type": "{{objectType}}",
                      "point": true,
                      "x": 32,
                      "y": 64,
                      "properties": [
                        {
                          "name": "npc_definition_id",
                          "type": "string",
                          "value": "{{npcDefinitionId}}"
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """);
    }

    private void WriteTiledXmlNpcReference(string relativePath, string spawnName, string npcDefinitionId,
        string objectType = "NpcSpawn", string layerName = "NPC Spawns")
    {
        var path = Path.Combine(_root, "prototype", "shared", "maps", "tiled", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <map>
              <objectgroup name="{{layerName}}">
                <object id="1" name="{{spawnName}}" type="{{objectType}}" x="32" y="64">
                  <properties>
                    <property name="npc_definition_id" type="string" value="{{npcDefinitionId}}" />
                  </properties>
                  <point/>
                </object>
              </objectgroup>
            </map>
            """);
    }

    private sealed class InMemoryNpcRepository : INpcRepository
    {
        private DateTimeOffset _clock = new(2026, 8, 4, 12, 0, 0, TimeSpan.Zero);
        private bool _corruptNextLoad;

        public Dictionary<string, NpcDefinitionRecord> Records { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, NpcReferenceSummaryRecord> ReferenceSummaries { get; } = new(StringComparer.Ordinal);

        public bool CorruptNextReloadAfterSave { get; init; }

        public void Put(NpcDefinitionRecord record) => Records[record.NpcDefinitionId] = record;

        public Task<IReadOnlyList<NpcDefinitionRecord>> ListAsync(
            string? search,
            CancellationToken cancellationToken = default)
        {
            var query = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
            var records = Records.Values
                .Where(record => query is null
                    || record.NpcDefinitionId.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || record.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(record => record.DisplayName, StringComparer.Ordinal)
                .ThenBy(record => record.NpcDefinitionId, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult<IReadOnlyList<NpcDefinitionRecord>>(records);
        }

        public Task<NpcDefinitionRecord?> LoadAsync(
            string npcDefinitionId,
            CancellationToken cancellationToken = default)
        {
            Records.TryGetValue(npcDefinitionId, out var record);
            if (record is not null && _corruptNextLoad)
            {
                _corruptNextLoad = false;
                record = record with { DisplayName = $"{record.DisplayName} Corrupt" };
            }

            return Task.FromResult(record);
        }

        public Task<NpcDefinitionRecord?> LoadForUpdateAsync(
            string npcDefinitionId,
            CancellationToken cancellationToken = default) =>
            LoadAsync(npcDefinitionId, cancellationToken);

        public Task<NpcDefinitionRecord> SaveDraftAsync(
            string npcDefinitionId,
            NpcDraft draft,
            DateTimeOffset? expectedUpdatedAtUtc,
            CancellationToken cancellationToken = default)
        {
            Records.TryGetValue(npcDefinitionId, out var existing);
            EnsureExpectedVersion(npcDefinitionId, existing, expectedUpdatedAtUtc);
            var timestamp = NextTimestamp();
            var saved = new NpcDefinitionRecord(
                npcDefinitionId,
                draft.DisplayName,
                "Draft",
                draft.VisualTexturePath,
                draft.SourceWidth,
                draft.SourceHeight,
                draft.VisualAnchorOffsetX,
                draft.VisualAnchorOffsetY,
                draft.VisualRenderScale,
                draft.FootprintWidthTiles,
                draft.FootprintHeightTiles,
                draft.MovementBehavior,
                draft.WanderRadiusTiles,
                draft.TickIntervalMs,
                draft.IdleChance,
                draft.InteractionEnabled,
                draft.InteractionRangeTiles,
                draft.DefaultInteraction,
                draft.DefaultDialogueId,
                draft.Notes,
                existing?.CreatedAtUtc ?? timestamp,
                timestamp,
                draft.VisualMode,
                CloneCompositeVisual(draft.CompositeVisual));
            Records[npcDefinitionId] = saved;
            _corruptNextLoad = CorruptNextReloadAfterSave;
            return Task.FromResult(saved);
        }

        public Task<NpcDefinitionRecord> SetPublicationAsync(
            string npcDefinitionId,
            string publicationState,
            DateTimeOffset? expectedUpdatedAtUtc,
            CancellationToken cancellationToken = default)
        {
            if (!Records.TryGetValue(npcDefinitionId, out var existing))
            {
                throw new NpcDefinitionNotFoundException(npcDefinitionId);
            }
            EnsureExpectedVersion(npcDefinitionId, existing, expectedUpdatedAtUtc);
            var saved = existing with
            {
                PublicationState = publicationState,
                UpdatedAtUtc = NextTimestamp()
            };
            Records[npcDefinitionId] = saved;
            return Task.FromResult(saved);
        }

        public Task DeleteAsync(
            string npcDefinitionId,
            DateTimeOffset? expectedUpdatedAtUtc,
            CancellationToken cancellationToken = default)
        {
            if (!Records.TryGetValue(npcDefinitionId, out var existing))
            {
                throw new NpcDefinitionNotFoundException(npcDefinitionId);
            }
            EnsureExpectedVersion(npcDefinitionId, existing, expectedUpdatedAtUtc);
            if (existing.PublicationState != "Disabled")
            {
                throw new NpcDefinitionDeleteRequiresDisabledException(npcDefinitionId);
            }

            Records.Remove(npcDefinitionId);
            return Task.CompletedTask;
        }

        public Task<NpcReferenceSummaryRecord> LoadKnownSpawnReferencesAsync(
            string npcDefinitionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ReferenceSummaries.TryGetValue(npcDefinitionId, out var summary)
                ? summary
                : new NpcReferenceSummaryRecord(npcDefinitionId, 0, [], false));

        private DateTimeOffset NextTimestamp()
        {
            _clock = _clock.AddMinutes(1);
            return _clock;
        }

        private static void EnsureExpectedVersion(
            string npcDefinitionId,
            NpcDefinitionRecord? existing,
            DateTimeOffset? expected)
        {
            if (existing is null)
            {
                if (expected is not null)
                {
                    throw new NpcDefinitionConcurrencyException(npcDefinitionId, null);
                }
                return;
            }

            if (expected is null || existing.UpdatedAtUtc != expected.Value)
            {
                throw new NpcDefinitionConcurrencyException(npcDefinitionId, existing.UpdatedAtUtc);
            }
        }

        private static RiggedSpriteVisualDescriptor? CloneCompositeVisual(
            RiggedSpriteVisualDescriptor? compositeVisual) =>
            compositeVisual is null
                ? null
                : JsonSerializer.Deserialize<RiggedSpriteVisualDescriptor>(JsonSerializer.Serialize(compositeVisual));
    }
}
