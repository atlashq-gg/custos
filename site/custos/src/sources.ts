// The pages of this site that come from the files of the repository. Each page has its title and
// its lead here, and no file in src/content/docs/. The other texts are in the i18n file.

import { slug, type SourceOptions, type SourcePage } from 'site-sources';
import strings from './content/i18n/en.json' with { type: 'json' };

const SPECIFICATION = 'developers/specification';

/** The chapters of the specification: the slug of the page, the file in spec/, and the lead. */
const chapters: { slug: string; file: string; description: string; status?: 'unstable' }[] = [
	{
		slug: 'discovery',
		file: '01-discovery.md',
		description: 'How the app finds the settings of a service from one URL.',
	},
	{
		slug: 'authentication',
		file: '02-authentication.md',
		description: 'How the user signs in, and how the app sends the access token.',
	},
	{
		slug: 'upload',
		file: '03-upload.md',
		description: 'How the app sends the map data file, and the responses of the service.',
	},
	{
		slug: 'versioning',
		file: '04-versioning.md',
		description: 'How the app and a service agree on a version of the contract.',
	},
	{
		slug: 'stream',
		file: '05-stream.md',
		description: 'How a service sends messages to the app.',
		status: 'unstable',
	},
	{
		slug: 'query',
		file: '06-query.md',
		description: 'How the user asks a service a question, and accepts or refuses a change.',
		status: 'unstable',
	},
];

const pages: SourcePage[] = [
	{
		id: 'about/releases',
		title: 'Release notes',
		description: 'The changes in each version of the Custos app and of the specification.',
		body: ({ file, t }) => [
			`## ${t('sources.releases.custos')}`,
			file('custos/CHANGELOG.md', { depth: 3 }),
			`## ${t('sources.releases.specification')}`,
			file('spec/CHANGELOG.md', { depth: 3 }),
		],
	},
	{
		id: 'guides/settings',
		title: 'Settings file',
		description: 'Custos reads its settings from one file. Each key has a default and an effect.',
		body: ({ section, settings, t }) => [
			section('custos/README.md', 'Configuration'),
			`## ${t('sources.settings.keys')}`,
			settings('custos/README.md', 'Configuration'),
		],
	},
	{
		id: SPECIFICATION,
		title: 'Specification',
		description: 'The contract between the Custos app and a service. It is the authority.',
		body: ({ file }) => [file('spec/README.md')],
	},
	...chapters.map((chapter): SourcePage => ({
		id: `${SPECIFICATION}/${chapter.slug}`,
		title: ({ title }) => title(`spec/${chapter.file}`),
		description: chapter.description,
		status: chapter.status,
		body: ({ file }) => [file(`spec/${chapter.file}`)],
	})),
	{
		id: `${SPECIFICATION}/changes`,
		title: 'Changes of the specification',
		description: 'The changes of the contract between the Custos app and a service.',
		body: ({ file }) => [file('spec/CHANGELOG.md')],
	},
	{
		id: 'developers/schemas',
		title: 'Schemas',
		description:
			'The JSON Schemas of the documents of the specification, each at a stable address.',
		body: ({ schemas }) => [schemas('spec/schemas', '/schemas/')],
	},
];

export const sources: SourceOptions = {
	pages,
	strings,
	routes: {
		'custos/CHANGELOG.md': `/about/releases/#${slug(strings['sources.releases.custos'])}`,
		'custos/README.md#configuration': '/guides/settings/',
		'spec/README.md': `/${SPECIFICATION}/`,
		...Object.fromEntries(
			chapters.map((chapter) => [`spec/${chapter.file}`, `/${SPECIFICATION}/${chapter.slug}/`])
		),
		'spec/CHANGELOG.md': `/${SPECIFICATION}/changes/`,
		'spec/schemas': '/developers/schemas/',
	},
};
