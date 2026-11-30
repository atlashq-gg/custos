using System.Net;
using Custos.Server.Discord;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Custos.Server.Tests.Infrastructure.UploadRequests;

namespace Custos.Server.Tests.Storage;

/// <summary>The targets of the stockpiles, the templates, and their history (issue #63).</summary>
public sealed class StockpileTargetTests
{
    private const long Guild = CustosFactory.GuildId;

    /// <summary>A guild that reads the records of <see cref="Guild"/>.</summary>
    private const long Reader = 5678;

    private static readonly Guid War = FakeWarApi.War142.WarId;

    private static readonly TargetActor Actor = new(400000000000000001, "test");

    private static readonly TargetEntry RifleCrates = new("RifleC", true, Minimum: 40);
    private static readonly TargetEntry Trucks = new("TruckC", false, Minimum: 2, Priority: 1);

    private CustosFactory _factory = null!;
    private AsyncServiceScope _scope;
    private StockpileTargets _targets = null!;
    private Guid _stockpile;

    [SetUp]
    public async Task SetUp()
    {
        _factory = new CustosFactory();
        using (var client = _factory.CreateAuthorizedClient())
        using (var response = await client.PostAsync(UploadPath, Body(SaveFile)))
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var db = _factory.CreateDb();
        _stockpile = await db
            .Stockpiles.Where(s => s.Name == null)
            .Select(s => s.StockpileId)
            .SingleAsync();
        _scope = _factory.Services.CreateAsyncScope();
        _targets = _scope.ServiceProvider.GetRequiredService<StockpileTargets>();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _scope.DisposeAsync();
        _factory.Dispose();
    }

    [Test]
    public async Task Merge_changes_and_removes_entries_and_replace_sets_the_full_list()
    {
        await SetAsync([RifleCrates, Trucks], TargetMode.Replace);

        var merged = await SetAsync(
            [new("RifleC", true), new("riflec", false, Priority: 2)],
            TargetMode.Merge
        );
        var replaced = await SetAsync([RifleCrates], TargetMode.Replace);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                merged.Value,
                Is.EqualTo(new[] { new TargetEntry("RifleC", false, null, 2), Trucks })
            );
            Assert.That(replaced.Value, Is.EqualTo(new[] { RifleCrates }));
            Assert.That(
                await _targets.GetAsync(Guild, _stockpile, default),
                Is.EqualTo(new[] { RifleCrates })
            );
        }
    }

    [TestCase("Unknown", 1, "The catalog has no code name \"Unknown\"")]
    [TestCase("RifleC", 0, "must be 1 or more")]
    public async Task Entry_is_refused(string codeName, int minimum, string reason)
    {
        var result = await SetAsync([new(codeName, false, minimum)], TargetMode.Replace);

        Assert.That(result.Refusal, Does.Contain(reason));
    }

    [Test]
    public async Task Entry_that_comes_two_times_is_refused()
    {
        var result = await SetAsync(
            [RifleCrates, RifleCrates with { Minimum = 5 }],
            TargetMode.Merge
        );

        Assert.That(result.Refusal, Does.Contain("RifleC crated more than one time"));
    }

    [Test]
    public async Task Guild_sets_its_own_targets_on_a_shared_stockpile()
    {
        await SetAsync([RifleCrates], TargetMode.Replace);
        var before = await _targets.SetAsync(
            Reader,
            _stockpile,
            [Trucks],
            TargetMode.Replace,
            Actor,
            default
        );
        await ShareAsync();

        var after = await _targets.SetAsync(
            Reader,
            _stockpile,
            [Trucks],
            TargetMode.Replace,
            Actor,
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(before.Refusal, Does.Contain("cannot read a stockpile"));
            Assert.That(after.Value, Is.EqualTo(new[] { Trucks }));
            Assert.That(
                await _targets.GetAsync(Guild, _stockpile, default),
                Is.EqualTo(new[] { RifleCrates })
            );
        }
    }

    [Test]
    public async Task Template_change_does_not_change_a_stockpile_it_was_applied_to()
    {
        var template = (
            await _targets.CreateTemplateAsync(Guild, "Seaport", [RifleCrates], Actor, default)
        ).Value!;
        await SetAsync([Trucks], TargetMode.Replace);

        var applied = await _targets.ApplyAsync(
            Guild,
            _stockpile,
            template.TemplateId,
            TargetMode.Merge,
            Actor,
            default
        );
        var updated = await _targets.UpdateTemplateAsync(
            Guild,
            template.TemplateId,
            [RifleCrates with { Minimum = 80 }],
            TargetMode.Merge,
            Actor,
            default
        );

        var history = await _targets.StockpileHistoryAsync(Guild, _stockpile, 10, default);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(applied.Value, Is.EqualTo(new[] { RifleCrates, Trucks }));
            Assert.That(
                updated.Value!.Entries,
                Is.EqualTo(new[] { RifleCrates with { Minimum = 80 } })
            );
            Assert.That(
                await _targets.GetAsync(Guild, _stockpile, default),
                Is.EqualTo(new[] { RifleCrates, Trucks })
            );
            Assert.That(
                history.Select(h => (h.Action, h.Mode, h.TemplateName)),
                Is.EqualTo(
                    new[] { ("apply", "merge", (string?)"Seaport"), ("set", "replace", null) }
                )
            );
            Assert.That(history[0].TemplateId, Is.EqualTo(template.TemplateId));
            Assert.That(history[0].UserId, Is.EqualTo(Actor.UserId));
        }
    }

    [Test]
    public async Task Template_comes_from_a_stockpile_or_from_a_template()
    {
        await SetAsync([RifleCrates, Trucks], TargetMode.Replace);

        var copy = (
            await _targets.CopyToTemplateAsync(Guild, "Depot", _stockpile, Actor, default)
        ).Value!;
        var fork = (
            await _targets.ForkTemplateAsync(
                Guild,
                "Depot (front)",
                copy.TemplateId,
                Actor,
                default
            )
        ).Value!;

        var history = await _targets.TemplateHistoryAsync(Guild, fork.TemplateId, 10, default);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(copy.Entries, Is.EqualTo(new[] { RifleCrates, Trucks }));
            Assert.That(fork.Entries, Is.EqualTo(copy.Entries));
            Assert.That(history.Single().Action, Is.EqualTo("fork"));
            Assert.That(history.Single().SourceTemplateId, Is.EqualTo(copy.TemplateId));
            Assert.That(
                (await _targets.TemplateHistoryAsync(Guild, copy.TemplateId, 10, default))
                    .Single()
                    .SourceStockpileId,
                Is.EqualTo(_stockpile)
            );
        }
    }

    [Test]
    public async Task Template_name_is_unique_without_regard_to_case()
    {
        await _targets.CreateTemplateAsync(Guild, "Seaport", [RifleCrates], Actor, default);
        var other = (await _targets.CreateTemplateAsync(Guild, "Depot", [], Actor, default)).Value!;

        var created = await _targets.CreateTemplateAsync(Guild, " SEAPORT ", [], Actor, default);
        var renamed = await _targets.RenameTemplateAsync(
            Guild,
            other.TemplateId,
            "seaport",
            Actor,
            default
        );
        var elsewhere = await _targets.CreateTemplateAsync(Reader, "Seaport", [], Actor, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(created.Refusal, Does.Contain("Another template has the name \"SEAPORT\""));
            Assert.That(renamed.Refusal, Does.Contain("Another template has the name"));
            Assert.That(elsewhere.Refusal, Is.Null);
        }
    }

    [Test]
    public async Task Template_name_follows_the_rules_of_a_label()
    {
        var result = await _targets.CreateTemplateAsync(Guild, "Seaport <b>", [], Actor, default);

        Assert.That(result.Refusal, Does.StartWith("A name permits letters"));
    }

    [Test]
    public async Task Deleted_template_keeps_its_history_and_the_stockpile_keeps_its_targets()
    {
        var template = (
            await _targets.CreateTemplateAsync(Guild, "Seaport", [RifleCrates], Actor, default)
        ).Value!;
        await _targets.ApplyAsync(
            Guild,
            _stockpile,
            template.TemplateId,
            TargetMode.Replace,
            Actor,
            default
        );

        await _targets.DeleteTemplateAsync(Guild, template.TemplateId, Actor, default);
        var applied = await _targets.ApplyAsync(
            Guild,
            _stockpile,
            template.TemplateId,
            TargetMode.Replace,
            Actor,
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await _targets.ListTemplatesAsync(Guild, default), Is.Empty);
            Assert.That(applied.Refusal, Does.Contain("no template with this ID"));
            Assert.That(
                (
                    await _targets.TemplateHistoryAsync(Guild, template.TemplateId, 10, default)
                ).Select(h => h.Action),
                Is.EqualTo(new[] { "delete", "create" })
            );
            Assert.That(
                await _targets.GetAsync(Guild, _stockpile, default),
                Is.EqualTo(new[] { RifleCrates })
            );
        }
    }

    [Test]
    public void File_entry_is_loose_without_crated_and_a_file_with_another_member_is_refused()
    {
        var (entries, _) = StockpileTargets.Parse("""[{ "code_name": "RifleC", "minimum": 40 }]""");
        var (_, refusal) = StockpileTargets.Parse("""[{ "code_name": "RifleC", "min": 40 }]""");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entries, Is.EqualTo(new[] { new TargetEntry("RifleC", false, 40) }));
            Assert.That(refusal, Does.StartWith("The file is not a valid list of targets"));
            Assert.That(
                StockpileTargets.Parse(StockpileTargets.ToJson([RifleCrates, Trucks])).Entries,
                Is.EqualTo(new[] { RifleCrates, Trucks })
            );
        }
    }

    [Test]
    public async Task Stockpile_names_have_the_label_and_the_name_and_a_reader_sees_shared_ones()
    {
        var records = _scope.ServiceProvider.GetRequiredService<GuildRecords>();
        var before = await records.StockpileNamesAsync((ulong)Reader, War, default);
        await ShareAsync();

        var names = await records.StockpileNamesAsync((ulong)Reader, War, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(before, Is.Empty);
            Assert.That(names.Select(n => n.Name), Has.All.StartsWith("Origin Test Depot "));
            Assert.That(
                names.Select(n =>
                    n.Name[(n.Name.LastIndexOf(", ", StringComparison.Ordinal) + 2)..]
                ),
                Is.EqualTo(new[] { "ATLAS REC", "Public" })
            );
            Assert.That(names.Select(n => n.StockpileId), Does.Contain(_stockpile));
        }
    }

    private Task<TargetResult<IReadOnlyList<TargetEntry>>> SetAsync(
        IReadOnlyList<TargetEntry> entries,
        TargetMode mode
    ) => _targets.SetAsync(Guild, _stockpile, entries, mode, Actor, default);

    private Task ShareAsync() =>
        _scope
            .ServiceProvider.GetRequiredService<GuildSettingsStore>()
            .SaveAsync(
                (ulong)Guild,
                GuildSettings.Default with
                {
                    Sharing = new SharingSettings { ReadGuildIds = [(ulong)Reader] },
                },
                Actor.UserId,
                "test",
                default
            );
}
