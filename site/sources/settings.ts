// The keys of a TOML example file with comments, as in the settings section of custos/README.md:
//
//   # The effect of the key. Default: 300.        a comment before one or more keys
//   upload_interval_seconds = 300                 a key with its default value
//   # save_dir = "/home/user/..."                 an optional key with no default
//   [overlay]                                     a table: the prefix of the next keys
//
// A comment applies to the keys that follow it, up to the next comment or blank line. The value
// of a key is its default. The sentence "Default: ..." of the comment repeats it, so the effect
// leaves it out.

import { cell, table } from './markdown.ts';

export interface Setting {
	/** The full key, for example `overlay.anchor`. */
	key: string;
	/** The default value as TOML, or `undefined` for a key with no default. */
	value?: string;
	effect: string;
}

const KEY = /^([A-Za-z0-9_-]+)\s*=\s*(.+)$/;
const DEFAULT = /\s*Defaults?: (?:"[^"]*"|[^".])*(?:\.|$)/;

export function settings(toml: string): Setting[] {
	const result: Setting[] = [];
	let table = '';
	let comment: string[] = [];
	let effect: string | undefined;

	for (const raw of toml.split('\n')) {
		const line = raw.trim();
		const commented = line.startsWith('#') ? line.replace(/^#\s?/, '') : undefined;
		const key = KEY.exec(commented ?? line);
		if (line === '') {
			comment = [];
			effect = undefined;
		} else if (/^\[[^\]]+\]$/.test(line)) {
			table = line.slice(1, -1);
			comment = [];
			effect = undefined;
		} else if (key) {
			if (comment.length > 0) effect = comment.join(' ');
			comment = [];
			const text = effect ?? '';
			const stated = /Defaults?: ((?:"[^"]*"|[^".])*)/.exec(text)?.[1]?.trim();
			result.push({
				key: table ? `${table}.${key[1]}` : key[1]!,
				value: commented === undefined ? key[2]!.trim() : stated,
				effect: text.replace(DEFAULT, '').trim(),
			});
		} else if (commented !== undefined) {
			comment.push(commented);
		}
	}
	return result;
}

/** The settings as a Markdown table. `t` gives the column heads and the word for no default. */
export function settingsTable(list: Setting[], t: (key: string) => string): string {
	return table(
		[t('sources.settings.key'), t('sources.settings.default'), t('sources.settings.effect')],
		list.map(({ key, value, effect }) => [
			`\`${key}\``,
			value === undefined ? t('sources.settings.none') : `\`${cell(value)}\``,
			cell(effect),
		])
	);
}
