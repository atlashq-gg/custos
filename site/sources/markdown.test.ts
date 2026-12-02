import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
	headingsFrom,
	linkTarget,
	marked,
	REPOSITORY,
	rewriteLinks,
	section,
	titleOf,
	withoutTitle,
} from './markdown.ts';

const readme = `# Project

Intro.

## Configuration

The keys.

\`\`\`sh
## not a heading
\`\`\`

### Secrets

A file.

## Next

Other text.
`;

test('a section ends at the next heading of the same level', () => {
	assert.equal(
		section(readme, 'Configuration'),
		'The keys.\n\n```sh\n## not a heading\n```\n\n### Secrets\n\nA file.'
	);
});

test('the intro of a section ends at the next heading of any level', () => {
	assert.equal(
		section(readme, 'Configuration', { intro: true }),
		'The keys.\n\n```sh\n## not a heading\n```'
	);
});

test('the last section ends at the end of the text', () => {
	assert.equal(section(readme, 'Next'), 'Other text.');
});

test('a missing heading stops the build', () => {
	assert.throws(() => section(readme, 'Settings'), /"Settings" does not exist/);
});

test('the text between two markers', () => {
	const text = 'a\n\n<!-- site:keys -->\n\n| A |\n|---|\n\n<!-- /site:keys -->\n\nb';
	assert.equal(marked(text, 'keys'), '| A |\n|---|');
	assert.throws(() => marked(text, 'other'), /markers of "other"/);
});

test('the title of a text', () => {
	assert.equal(titleOf(readme), 'Project');
	assert.equal(withoutTitle(readme).split('\n')[0], 'Intro.');
	assert.equal(withoutTitle('Intro.\n\n## Two'), 'Intro.\n\n## Two');
});

test('the headings move, and a heading in a code block stays', () => {
	const moved = headingsFrom(section(readme, 'Configuration'), 4);
	assert.match(moved, /^#### Secrets$/m);
	assert.match(moved, /^## not a heading$/m);
	assert.equal(headingsFrom('## A\n\n### B', 3), '### A\n\n#### B');
	assert.throws(() => headingsFrom('A\n===', 2), /not an ATX heading/);
});

const routes = {
	'spec/01-discovery.md': '/developers/specification/discovery/',
	'spec/schemas': '/developers/schemas/',
	'server/README.md#configuration': '/run/configure/#server-settings',
	'custos/CHANGELOG.md': '/releases/#custos',
};
const files = (path: string) => path === 'server/catalog';
const target = (url: string, from: string) => linkTarget(url, from, routes, files);

test('a link to a rendered file goes to its page', () => {
	assert.equal(target('01-discovery.md', 'spec/04-versioning.md'), routes['spec/01-discovery.md']);
	assert.equal(
		target('01-discovery.md#features', 'spec/05-stream.md'),
		'/developers/specification/discovery/#features'
	);
	assert.equal(
		target('#features', 'spec/01-discovery.md'),
		'/developers/specification/discovery/#features'
	);
});

test('a link to a rendered section goes to its page', () => {
	assert.equal(
		target('../server/README.md#configuration', 'deploy/README.md'),
		'/run/configure/#server-settings'
	);
	assert.equal(target('#configuration', 'server/README.md'), '/run/configure/#server-settings');
});

test('a page with an anchor keeps its anchor', () => {
	assert.equal(target('../custos/CHANGELOG.md#040', 'spec/README.md'), '/releases/#custos');
});

test('a link into a rendered folder goes to the page of the folder', () => {
	assert.equal(target('schemas/', 'spec/README.md'), '/developers/schemas/');
	assert.equal(target('schemas/query.schema.json', 'spec/06-query.md'), '/developers/schemas/');
});

test('a link to a file that no page renders goes to GitHub', () => {
	assert.equal(
		target('#events', 'server/README.md'),
		`${REPOSITORY}/blob/main/server/README.md#events`
	);
	assert.equal(
		target('../docs/adr/0006-x.md', 'spec/README.md'),
		`${REPOSITORY}/blob/main/docs/adr/0006-x.md`
	);
	assert.equal(target('catalog/', 'server/README.md'), `${REPOSITORY}/tree/main/server/catalog`);
});

test('a link with a scheme, or out of the repository, stays', () => {
	assert.equal(target('https://example.com/a.md', 'spec/README.md'), undefined);
	assert.equal(target('mailto:a@example.com', 'spec/README.md'), undefined);
	assert.equal(target('../../a.md', 'spec/README.md'), undefined);
});

test('the links and the definitions of a text change, and code stays', () => {
	const text = [
		'See [one](01-discovery.md) and [two][2], or [01-discovery.md](01-discovery.md#features).',
		'',
		'`[code](01-discovery.md)`',
		'',
		'[2]: ../docs/adr/0006-x.md',
	].join('\n');
	assert.equal(
		rewriteLinks(text, (url) => target(url, 'spec/README.md')),
		[
			'See [one](/developers/specification/discovery/) and [two][2], or ' +
				'[01-discovery.md](/developers/specification/discovery/#features).',
			'',
			'`[code](01-discovery.md)`',
			'',
			`[2]: ${REPOSITORY}/blob/main/docs/adr/0006-x.md`,
		].join('\n')
	);
});
