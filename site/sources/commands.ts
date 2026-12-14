// The Discord commands of a C# project, from the attributes of NetCord:
//
//   [SlashCommand("optio", "...")]           a class: a command
//   [SubSlashCommand("schedules", "...")]    a class in it: a group of subcommands
//   [SubSlashCommand("list", "...")]         a method: a subcommand
//   [SlashCommandParameter(Name = "id", Description = "...")]   a parameter: an option
//
// The preconditions of a method, of the classes that hold it, and `DefaultGuildPermissions` of
// the command give the role that can use the subcommand.

import {
	readClasses,
	stringValue,
	type Argument,
	type Attribute,
	type Class,
	type Token,
} from './csharp.ts';
import { cell, table } from './markdown.ts';

export const ROLES = ['member', 'moderator', 'admin', 'operator'] as const;
export type Role = (typeof ROLES)[number];

export interface Option {
	name: string;
	description: string;
	optional: boolean;
}

export interface Command {
	/** The full name without the slash, for example `custos targets view`. */
	name: string;
	description: string;
	role: Role;
	/** The kind of access to the records that the command needs, for example `read`. */
	access?: string;
	options: Option[];
}

const ADMINISTRATOR = 'Permissions.Administrator';

/** The preconditions of the code and the role that each gives. A precondition with `access`
 * gives the access to the records that its argument names, for example `GuildAccess.Read`. */
const GUARDS: Record<string, Role> = {
	RequireOperator: 'operator',
	RequireModerator: 'moderator',
	RequireGuildAccess: 'member',
};

/** The value of an argument: a string, or a constant in the scope of `classes`. */
function evaluate(tokens: Token[], scope: Class[], all: Class[]): string {
	const parts: string[] = [];
	for (const token of tokens) {
		if (token.text === '+') continue;
		const literal = stringValue(token);
		if (literal !== undefined) {
			parts.push(literal);
			continue;
		}
		const constant = [...scope]
			.reverse()
			.flatMap((type) => all.filter((other) => pathOf(other) === pathOf(type)))
			.map((type) => type.constants[token.text])
			.find(Boolean);
		parts.push(constant ? evaluate(constant, scope, all) : token.text);
	}
	return parts.join('');
}

/** The full name of a class in its file, for example `AdminCommands.SettingsCommands`. */
function pathOf(type: Class): string {
	return [...type.outer, type.name].join('.');
}

function attribute(attributes: Attribute[], name: string): Attribute | undefined {
	return attributes.find((entry) => entry.name === name);
}

function argument(
	entry: Attribute | undefined,
	name: string,
	position: number
): Argument | undefined {
	return (
		entry?.args.find((arg) => arg.name === name) ?? entry?.args.filter((arg) => !arg.name)[position]
	);
}

/** The role of a precondition, or `undefined` for an attribute that is not a precondition. */
function guard(
	entry: Attribute,
	text: (arg: Argument) => string
): { role: Role; access?: string } | undefined {
	if (entry.name === 'RequireUserPermissions') {
		if (entry.args.some((arg) => text(arg).includes(ADMINISTRATOR))) return { role: 'admin' };
		throw new Error(`The precondition ${entry.name} has no known permission.`);
	}
	const role = GUARDS[entry.name];
	if (role === 'member' && entry.args[0]) {
		return { role, access: text(entry.args[0]).replace(/^.*\./, '').toLowerCase() };
	}
	if (role) return { role };
	if (/^Require/.test(entry.name)) throw new Error(`The precondition ${entry.name} is not known.`);
	return undefined;
}

/** The commands of the C# files. Each item of `files` is the code of one file. */
export function commands(files: string[]): Command[] {
	const all = files.flatMap(readClasses);
	const parts = (path: string) => all.filter((type) => pathOf(type) === path);
	const result: Command[] = [];

	for (const root of all.filter((type) => attribute(type.attributes, 'SlashCommand'))) {
		const rootAttribute = attribute(root.attributes, 'SlashCommand')!;
		const rootText = (arg: Argument) => evaluate(arg.tokens, [root], all);
		const rootName = rootText(argument(rootAttribute, 'Name', 0)!);
		const permissions = argument(rootAttribute, 'DefaultGuildPermissions', -1);
		const hidden = permissions !== undefined && rootText(permissions).includes(ADMINISTRATOR);

		// The class of a command or a group, with each part of a partial class, and the classes of
		// its subcommand groups.
		const visit = (type: Class, path: string[], scope: Class[], guards: Attribute[]): void => {
			const inScope = [...scope, type];
			const text = (arg: Argument) => evaluate(arg.tokens, inScope, all);
			const own = parts(pathOf(type));
			const inherited = [...guards, ...own.flatMap((part) => part.attributes)];
			for (const method of own.flatMap((part) => part.methods)) {
				const sub = attribute(method.attributes, 'SubSlashCommand');
				if (!sub) continue;
				const strictest = [...inherited, ...method.attributes]
					.map((entry) => guard(entry, text))
					.filter((entry) => entry !== undefined)
					.sort((a, b) => ROLES.indexOf(b.role) - ROLES.indexOf(a.role))[0];
				result.push({
					name: [...path, text(argument(sub, 'Name', 0)!)].join(' '),
					description: text(argument(sub, 'Description', 1)!),
					role: strictest?.role ?? (hidden ? 'admin' : 'member'),
					access: strictest?.access,
					options: method.parameters.map((parameter) => {
						const option = attribute(parameter.attributes, 'SlashCommandParameter');
						const optionName = argument(option, 'Name', -1);
						const description = argument(option, 'Description', -1);
						return {
							name: optionName ? text(optionName) : parameter.name,
							description: description ? text(description) : '',
							optional: parameter.optional,
						};
					}),
				});
			}
			for (const group of all.filter((other) => other.outer.join('.') === pathOf(type))) {
				const sub = attribute(group.attributes, 'SubSlashCommand');
				if (sub) visit(group, [...path, text(argument(sub, 'Name', 0)!)], inScope, inherited);
			}
		};
		visit(root, [rootName], [], []);
	}
	return result;
}

/** An option in a table cell: its name, the word for an optional option, and its description. */
function optionText(option: Option, optional: string): string {
	const name = `\`${option.name}\`${option.optional ? ` (${optional})` : ''}`;
	return option.description ? `${name}: ${cell(option.description)}` : name;
}

/**
 * The commands as Markdown: one section for each role, in the order of `ROLES`, with one table.
 * `t` gives the texts of the site: `sources.commands.<role>` for the headings, and the column
 * heads.
 */
export function commandTables(list: Command[], t: (key: string) => string): string {
	const optional = t('sources.commands.optional');
	return ROLES.flatMap((role) => {
		const rows = list.filter((command) => command.role === role);
		if (rows.length === 0) return [];
		const access = rows.some((command) => command.access);
		const head = [
			t('sources.commands.command'),
			t('sources.commands.options'),
			...(access ? [t('sources.commands.access')] : []),
			t('sources.commands.description'),
		];
		const body = rows.map((command) => [
			`\`/${command.name}\``,
			command.options.map((option) => optionText(option, optional)).join('<br>'),
			...(access ? [command.access ? `\`${command.access}\`` : ''] : []),
			cell(command.description),
		]);
		return [`## ${t(`sources.commands.${role}`)}`, table(head, body)];
	}).join('\n\n');
}
