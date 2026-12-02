// The content loader of the pages that come from the files of the repository: the changelogs, the
// specification, the schemas, and the references of the settings and the commands. The loader
// reads the files at each build, so a change of a file changes its page at the next build.

import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { docsLoader } from '@astrojs/starlight/loaders';
import type { Loader } from 'astro/loaders';
import { commands, commandTables } from './commands.ts';
import {
	codeBlock,
	headingsFrom,
	linkTarget,
	marked,
	rewriteLinks,
	section,
	titleOf,
	withoutTitle,
	type Routes,
} from './markdown.ts';
import { settings, settingsTable } from './settings.ts';

export type { Routes } from './markdown.ts';
/** The anchor of a heading, as the sites and GitHub make it. */
export { slug } from 'github-slugger';

/** Where the content of a repository file starts: the level of its highest heading. */
interface Depth {
	depth?: number;
}

/** The reader of the repository files for the body of a page. Each path is from the root. */
export interface Repository {
	/** A file without its title. */
	file(path: string, options?: Depth): string;
	/** The section of a file below a heading ({@link section}). */
	section(path: string, heading: string, options?: Depth & { intro?: boolean }): string;
	/** The text of a file between two markers ({@link marked}). */
	marked(path: string, name: string, options?: Depth): string;
	/** The text of the H1 of a file. */
	title(path: string): string;
	/** A text of the site from its i18n file. */
	t(key: string): string;
	/** The table of the keys in the TOML example of a section of a file. */
	settings(path: string, heading: string): string;
	/** The tables of the Discord commands in the C# files of each folder, by role. */
	commands(folders: string[]): string;
	/** Each JSON Schema of a folder: its title, its description, a link to the file below
	 * `address`, and its text. */
	schemas(folder: string, address: string): string;
}

export interface SourcePage {
	/** The path of the page, for example `developers/schemas`. */
	id: string;
	title: string | ((repository: Repository) => string);
	/** The lead of the page. */
	description: string;
	status?: 'experimental' | 'unstable' | 'untested';
	/** The parts of the body, in Markdown. */
	body: (repository: Repository) => string[];
}

export interface SourceOptions {
	pages: SourcePage[];
	/** The repository paths that a page of the site renders. A link to another path goes to
	 * GitHub. */
	routes: Routes;
	/** The i18n texts of the site in the default language. */
	strings: Record<string, string>;
}

function reader(root: string, routes: Routes, strings: Record<string, string>, read: Set<string>) {
	const text = (path: string) => {
		const full = join(root, path);
		read.add(full);
		return readFileSync(full, 'utf8');
	};
	const isDirectory = (path: string) =>
		statSync(join(root, path), { throwIfNoEntry: false })?.isDirectory() ?? false;
	const links = (path: string, markdown: string) =>
		rewriteLinks(markdown, (url) => linkTarget(url, path, routes, isDirectory));
	const t = (key: string) => {
		const value = strings[key];
		if (value === undefined) throw new Error(`The i18n file has no key "${key}".`);
		return value;
	};
	const files = (folder: string, extension: string) =>
		readdirSync(join(root, folder))
			.filter((name) => name.endsWith(extension))
			.sort()
			.map((name) => `${folder}/${name}`);

	const repository: Repository = {
		file: (path, { depth = 2 } = {}) => headingsFrom(links(path, withoutTitle(text(path))), depth),
		section: (path, heading, { depth = 2, intro } = {}) =>
			headingsFrom(links(path, section(text(path), heading, { intro })), depth),
		marked: (path, name, { depth = 2 } = {}) =>
			headingsFrom(links(path, marked(text(path), name)), depth),
		title: (path) => titleOf(text(path)),
		t,
		settings: (path, heading) =>
			settingsTable(settings(codeBlock(section(text(path), heading), 'toml')), t),
		commands: (folders) =>
			commandTables(
				folders.flatMap((folder) => commands(files(folder, '.cs').map(text))),
				t
			),
		schemas: (folder, address) =>
			files(folder, '.json')
				.map((path) => {
					const json = text(path);
					const schema = JSON.parse(json) as { title?: string; description?: string };
					const name = path.slice(folder.length + 1);
					return [
						`## ${schema.title ?? name}`,
						schema.description,
						`${t('sources.schemas.file')} [${name}](${address}${name})`,
						`\`\`\`json\n${json.trim()}\n\`\`\``,
					]
						.filter(Boolean)
						.join('\n\n');
				})
				.join('\n\n'),
	};
	return repository;
}

/**
 * The loader of the docs collection: the pages of `src/content/docs/` as Starlight loads them,
 * and the pages of `pages`. A page of `pages` must not also have a file.
 */
export function repositoryDocs({ pages, routes, strings }: SourceOptions): Loader {
	return {
		name: 'repository-docs',
		async load(context) {
			await docsLoader().load(context);
			const root = fileURLToPath(new URL('../../', context.config.root));
			const read = new Set<string>();
			const repository = reader(root, routes, strings, read);

			const sync = async () => {
				for (const page of pages) {
					if (context.store.get(page.id)?.filePath) {
						throw new Error(`The page ${page.id} comes from the repository, and has a file too.`);
					}
					const body = page.body(repository).join('\n\n');
					const title = typeof page.title === 'string' ? page.title : page.title(repository);
					const data = await context.parseData({
						id: page.id,
						data: { title, description: page.description, status: page.status },
					});
					// The address of the page in the docs folder, where no file exists, applies the
					// Markdown plugins of Starlight: the asides and the links of the headings.
					const fileURL = new URL(`src/content/docs/${page.id}.md`, context.config.root);
					context.store.set({
						id: page.id,
						data,
						body,
						rendered: await context.renderMarkdown(body, { fileURL }),
						digest: context.generateDigest(body),
					});
				}
			};
			await sync();

			// In the development server, a change of a file renders the pages again.
			context.watcher?.add([...read]);
			context.watcher?.on('change', (path) => {
				if (read.has(path)) sync().catch((error) => context.logger.error(String(error)));
			});
		},
	};
}
