using Custos.Server.Discord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Custos.Server.Tests.Discord;

/// <summary>The command service builds the commands of the server without Discord, so a name, a
/// description, or an option that the service refuses fails here and not at the start.</summary>
public sealed class CommandDefinitionTests
{
    [Test]
    public async Task Custos_has_the_target_and_template_groups_with_the_mode_choices()
    {
        var service =
            new ApplicationCommandService<
                ApplicationCommandContext,
                AutocompleteInteractionContext
            >();
        service.AddModules(typeof(DiscordSetup).Assembly);

        var commands = new List<ApplicationCommandProperties>();
        foreach (var command in service.GetCommands())
            commands.Add(await command.GetRawValueAsync());
        var custos = commands.OfType<SlashCommandProperties>().Single(c => c.Name == "custos");
        var targets = custos.Options!.Single(o => o.Name == "targets");
        var mode = targets
            .Options!.Single(o => o.Name == "set")
            .Options!.Single(o => o.Name == "mode");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                custos.Options!.Select(o => o.Name),
                Is.EquivalentTo(new[] { "label", "targets", "template" })
            );
            Assert.That(
                targets.Options!.Select(o => o.Name),
                Is.EquivalentTo(new[] { "view", "set", "apply", "history" })
            );
            Assert.That(
                custos.Options!.Single(o => o.Name == "template").Options!.Select(o => o.Name),
                Is.EquivalentTo(
                    new[] { "list", "view", "create", "update", "rename", "delete", "history" }
                )
            );
            Assert.That(
                mode.Choices!.Select(c => c.Name),
                Is.EquivalentTo(new[] { "Replace", "Merge" })
            );
        }
    }
}
