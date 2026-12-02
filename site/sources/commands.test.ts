import assert from 'node:assert/strict';
import { test } from 'node:test';
import { commands, commandTables } from './commands.ts';
import { tokenize } from './csharp.ts';

// A command in two files of a partial class, with a constant, a group, and the preconditions.
const records = `
/// <summary><c>/records</c>: the commands for the members.</summary>
[SlashCommand(
    "records",
    "Records",
    Contexts = [InteractionContextType.Guild]
)]
public sealed partial class RecordCommands(Labels labels)
    : ApplicationCommandModule<ApplicationCommandContext>
{
    public const string StructureOption = "structure";

    [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Label)]
    [SubSlashCommand("label", "Change the label of a structure")]
    public async Task<InteractionMessageProperties> LabelAsync(
        [SlashCommandParameter(Name = StructureOption, Description = "The structure")]
            string structure,
        [SlashCommandParameter(
            Name = "label",
            Description = "The new label. " + "Without it, none."
        )]
            string? label = null
    )
    {
        var text = $"A {(label is null ? "removed" : "new")} label {{ }}";
        return Reply(text);
    }
}
`;

const targets = `
public sealed partial class RecordCommands
{
    // [SubSlashCommand("comment", "Not a command")]
    [SubSlashCommand("targets", "The targets of a stockpile")]
    public sealed class TargetCommands(Targets targets)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("view", "Show the targets")]
        public Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(Name = StructureOption, Description = "The stockpile")] string id
        ) => Reply(r => r.View(id));
    }
}
`;

const admin = `
[SlashCommand(Name, "Administration", DefaultGuildPermissions = Permissions.Administrator)]
public sealed class AdminCommands : ApplicationCommandModule<ApplicationCommandContext>
{
    public const string Name = "recordsadmin";

    [SubSlashCommand("view", "Show the settings")]
    public Task<InteractionMessageProperties> ViewAsync() => Show();

    [SubSlashCommand("settings", "The settings")]
    public sealed class SettingsCommands : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireModerator]
        [SubSlashCommand("list", "List the settings")]
        public Task<InteractionMessageProperties> ListAsync() => List();
    }
}

[SlashCommand("ops", "Operation")]
public sealed class OperatorCommands : ApplicationCommandModule<ApplicationCommandContext>
{
    public const string Name = "other";

    [RequireOperator]
    [SubSlashCommand("usage", "The use")]
    public Task<InteractionMessageProperties> UsageAsync(
        [SlashCommandParameter(Name = "guild_id", Description = "A guild")] string? guildId = null
    ) => Usage(guildId);
}
`;

test('the tokens skip comments, and keep strings with braces whole', () => {
	const tokens = tokenize('a /* b */ "c{d}" $"e{f("}")}" // g\n#if X\nh');
	assert.deepEqual(
		tokens.map((token) => token.text),
		['a', '"c{d}"', '$"e{f("}")}"', 'h']
	);
});

test('each subcommand with its options, its role, and its access', () => {
	assert.deepEqual(commands([records, targets]), [
		{
			name: 'records label',
			description: 'Change the label of a structure',
			role: 'member',
			access: 'label',
			options: [
				{ name: 'structure', description: 'The structure', optional: false },
				{ name: 'label', description: 'The new label. Without it, none.', optional: true },
			],
		},
		{
			name: 'records targets view',
			description: 'Show the targets',
			role: 'member',
			access: 'read',
			options: [{ name: 'structure', description: 'The stockpile', optional: false }],
		},
	]);
});

test('a precondition gives the role, else the default permissions of the command', () => {
	const found = commands([admin]).map(({ name, role }) => [name, role]);
	assert.deepEqual(found, [
		['recordsadmin view', 'admin'],
		['recordsadmin settings list', 'moderator'],
		['ops usage', 'operator'],
	]);
});

test('an unknown precondition stops the build', () => {
	const code =
		'[SlashCommand("a", "A")] class A { [RequireOwner] [SubSlashCommand("b", "B")] void B() {} }';
	assert.throws(() => commands([code]), /RequireOwner is not known/);
});

test('one table for each role, in the order of the roles', () => {
	const t = (key: string) => key.replace('sources.commands.', '');
	const markdown = commandTables([...commands([admin]), ...commands([records])], t);
	assert.deepEqual(
		markdown.split('\n').filter((line) => line.startsWith('## ')),
		['## member', '## moderator', '## admin', '## operator']
	);
	assert.ok(
		markdown.includes(
			'| `/records label` | `structure`: The structure<br>`label` (optional): The new label. ' +
				'Without it, none. | `label` | Change the label of a structure |'
		)
	);
	assert.ok(
		markdown.includes(
			'| command | options | description |\n| --- | --- | --- |\n| `/recordsadmin view` |'
		)
	);
});
