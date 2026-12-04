// The pages of this site that come from the files of the repository. Each page has its title and
// its lead here, and no file in src/content/docs/. The other texts are in the i18n file.

import { slug, type SourceOptions } from 'site-sources';
import strings from './content/i18n/en.json' with { type: 'json' };

/** The anchor of a heading whose text is in the i18n file. */
const anchor = (key: keyof typeof strings) => slug(strings[key]);

export const sources: SourceOptions = {
	strings,
	pages: [
		{
			id: 'commands',
			title: 'Discord commands',
			description:
				'The commands of the Optio bot and of the records bot, by the role that can use them.',
			body: ({ commands, t }) => [
				`:::note\n${t('sources.commands.note')}\n:::`,
				commands(['optio/Optio/Discord', 'server/Custos.Server/Discord']),
			],
		},
		{
			id: 'releases',
			title: 'Release notes',
			description: 'The changes in each version of Optio and of Custos Server.',
			body: ({ file, t }) => [
				`## ${t('sources.releases.optio')}`,
				file('optio/CHANGELOG.md', { depth: 3 }),
				`## ${t('sources.releases.server')}`,
				file('server/CHANGELOG.md', { depth: 3 }),
			],
		},
		{
			id: 'run/configure',
			title: 'Configure',
			description: 'The settings and the secrets of Optio and Custos Server.',
			body: ({ marked, section, t }) => [
				`## ${t('sources.configure.optio')}`,
				section('optio/README.md', 'Configuration', { depth: 3 }),
				`## ${t('sources.configure.server')}`,
				section('server/README.md', 'Configuration', { depth: 3 }),
				`### ${t('sources.configure.mcp')}`,
				marked('server/README.md', 'mcp-settings', { depth: 4 }),
				`## ${t('sources.configure.secrets')}`,
				section('server/README.md', 'Discord', { depth: 3, intro: true }),
			],
		},
	],
	routes: {
		'optio/CHANGELOG.md': `/releases/#${anchor('sources.releases.optio')}`,
		'server/CHANGELOG.md': `/releases/#${anchor('sources.releases.server')}`,
		'optio/README.md#configuration': `/run/configure/#${anchor('sources.configure.optio')}`,
		'server/README.md#configuration': `/run/configure/#${anchor('sources.configure.server')}`,
	},
};
