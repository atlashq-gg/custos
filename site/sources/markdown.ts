// Helpers that cut and change the Markdown of a repository file before the site renders it. Each
// helper parses the text with Sätteri, the Markdown processor of the sites, and changes only the
// parts of the text that it finds in the tree. Thus a heading in a code block is not a heading.

import { posix } from 'node:path';
import { markdownToMdast } from 'satteri';

interface Node {
	type: string;
	depth?: number;
	url?: string;
	lang?: string | null;
	value?: string;
	children?: Node[];
	position?: { start: { offset: number }; end: { offset: number } };
}

/** The repository on GitHub. A link to a file that no page renders goes to this repository. */
export const REPOSITORY = 'https://github.com/atlashq-gg/custos';

/** Repository paths, with an optional `#anchor`, and the path of the page that renders each. */
export type Routes = Record<string, string>;

function parse(markdown: string): Node[] {
	return (markdownToMdast(markdown) as Node).children ?? [];
}

function start(node: Node): number {
	return node.position!.start.offset;
}

function end(node: Node): number {
	return node.position!.end.offset;
}

function visit(nodes: Node[], callback: (node: Node) => void): void {
	for (const node of nodes) {
		callback(node);
		visit(node.children ?? [], callback);
	}
}

/** The plain text of a node, for example the text of a heading without its marks. */
function textOf(node: Node): string {
	return node.value ?? (node.children ?? []).map(textOf).join('');
}

/** The text of the first H1. */
export function titleOf(markdown: string): string {
	const heading = parse(markdown).find((node) => node.type === 'heading' && node.depth === 1);
	if (!heading) throw new Error('The text has no H1.');
	return textOf(heading);
}

/** Replaces each range [from, to) of the text. The ranges must not overlap. */
function replace(markdown: string, changes: { from: number; to: number; text: string }[]): string {
	return changes
		.sort((a, b) => b.from - a.from)
		.reduce(
			(text, { from, to, text: value }) => text.slice(0, from) + value + text.slice(to),
			markdown
		);
}

/**
 * The content below the first top-level heading with the text `heading`, without the heading. The
 * section ends at the next heading of the same or a higher level. With `intro`, it ends at the next
 * heading of any level.
 */
export function section(markdown: string, heading: string, { intro = false } = {}): string {
	const nodes = parse(markdown);
	const index = nodes.findIndex((node) => node.type === 'heading' && textOf(node) === heading);
	if (index === -1) throw new Error(`The heading "${heading}" does not exist.`);
	const depth = nodes[index]!.depth!;
	const next = nodes
		.slice(index + 1)
		.find((node) => node.type === 'heading' && (intro || node.depth! <= depth));
	return markdown.slice(end(nodes[index]!), next ? start(next) : undefined).trim();
}

/**
 * The text between the markers `<!-- site:name -->` and `<!-- /site:name -->`. Use a marker only
 * where a heading gives no stable boundary.
 */
export function marked(markdown: string, name: string): string {
	const open = `<!-- site:${name} -->`;
	const close = `<!-- /site:${name} -->`;
	const from = markdown.indexOf(open);
	const to = markdown.indexOf(close, from);
	if (from === -1 || to === -1) throw new Error(`The markers of "${name}" do not exist.`);
	return markdown.slice(from + open.length, to).trim();
}

/** The text without its first heading, if that heading is the H1 at the start: the title. */
export function withoutTitle(markdown: string): string {
	const [first] = parse(markdown);
	return first?.type === 'heading' && first.depth === 1
		? markdown.slice(end(first)).trim()
		: markdown;
}

/** Moves each top-level heading by the same number of levels, so that the highest is `depth`. */
export function headingsFrom(markdown: string, depth: number): string {
	const headings = parse(markdown).filter((node) => node.type === 'heading');
	if (headings.length === 0) return markdown;
	const shift = depth - Math.min(...headings.map((node) => node.depth!));
	return replace(
		markdown,
		headings.map((node) => {
			const marks = '#'.repeat(node.depth!);
			if (!markdown.startsWith(marks, start(node))) {
				throw new Error(`The heading "${textOf(node)}" is not an ATX heading (# Heading).`);
			}
			const level = Math.min(Math.max(node.depth! + shift, 1), 6);
			return { from: start(node), to: start(node) + marks.length, text: '#'.repeat(level) };
		})
	);
}

/**
 * The target of a link in the repository file `from`: the page that renders the target, or the
 * file on GitHub. `undefined` for a link that leaves the text as it is: a link with a scheme, or
 * a link to a path outside the repository.
 */
export function linkTarget(
	url: string,
	from: string,
	routes: Routes,
	isDirectory: (path: string) => boolean
): string | undefined {
	if (/^[a-z][a-z0-9+.-]*:|^\/\//i.test(url)) return undefined;
	const hash = url.indexOf('#');
	const path = hash === -1 ? url : url.slice(0, hash);
	const anchor = hash === -1 ? '' : url.slice(hash + 1);
	const joined = path.startsWith('/') ? path.slice(1) : posix.join(posix.dirname(from), path);
	const target = path === '' ? from : posix.normalize(joined).replace(/\/$/, '');
	if (target === '..' || target.startsWith('../')) return undefined;

	const exact = anchor ? routes[`${target}#${anchor}`] : undefined;
	if (exact) return exact;
	const page = routes[target];
	if (page) return anchor && !page.includes('#') ? `${page}#${anchor}` : page;
	for (let parent = posix.dirname(target); parent !== '.'; parent = posix.dirname(parent)) {
		if (routes[parent]) return routes[parent];
	}
	const kind = isDirectory(target) ? 'tree' : 'blob';
	return `${REPOSITORY}/${kind}/main/${target}${anchor ? `#${anchor}` : ''}`;
}

/** Changes the target of each link and each link definition of the text with `target`. */
export function rewriteLinks(
	markdown: string,
	target: (url: string) => string | undefined
): string {
	const changes: { from: number; to: number; text: string }[] = [];
	visit(parse(markdown), (node) => {
		if (!['link', 'definition', 'image'].includes(node.type) || !node.url) return;
		const url = target(node.url);
		// The tree holds the decoded URL. A URL with escapes in the text keeps its target.
		const at = markdown.lastIndexOf(node.url, end(node) - node.url.length);
		if (url === undefined || url === node.url || at < start(node)) return;
		changes.push({ from: at, to: at + node.url.length, text: url });
	});
	return replace(markdown, changes);
}

/** The first code block of the text in the language `lang`. */
export function codeBlock(markdown: string, lang: string): string {
	const block = parse(markdown).find((node) => node.type === 'code' && node.lang === lang);
	if (!block) throw new Error(`The text has no code block in the language "${lang}".`);
	return block.value ?? '';
}

/** The text of a table cell: no line break, and an escaped pipe. */
export function cell(text: string): string {
	return text.replace(/\s*\n\s*/g, ' ').replace(/\|/g, '\\|');
}

/** A Markdown table. */
export function table(head: string[], rows: string[][]): string {
	const line = (cells: string[]) => `| ${cells.join(' | ')} |`;
	return [line(head), line(head.map(() => '---')), ...rows.map(line)].join('\n');
}
