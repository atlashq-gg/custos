import { defineRouteMiddleware } from '@astrojs/starlight/route-data';
import { getCollection } from 'astro:content';
import config from 'virtual:starlight/user-config';
import { currentSection, isWip, linksOf } from './utils.ts';

const prefixes = Object.keys(config.locales ?? {}).filter((key) => key !== 'root');

/** The path of a page without its locale prefix, with a slash at each end. */
function normalize(path: string): string {
	const parts = path.split('/').filter(Boolean);
	if (parts.length > 0 && prefixes.includes(parts[0]!)) parts.shift();
	return parts.length === 0 ? '/' : `/${parts.join('/')}/`;
}

let pages: Promise<Set<string>> | undefined;

/** The paths of all pages that have content, in any language. */
function existingPages(): Promise<Set<string>> {
	pages ??= getCollection('docs').then(
		(entries) => new Set(entries.map((entry) => normalize(entry.id === 'index' ? '/' : entry.id)))
	);
	return pages;
}

/**
 * Marks each sidebar link to a page with no content as WIP, so that the sidebar shows it with no
 * link, and makes the previous and next links skip the WIP entries.
 */
export const onRequest = defineRouteMiddleware(async (context) => {
	const route = context.locals.starlightRoute;
	const existing = await existingPages();
	const all = linksOf(route.sidebar);

	for (const link of all) {
		const internal = link.href.startsWith('/');
		if (internal && !existing.has(normalize(link.href))) link.attrs['data-wip'] = '';
	}

	// The previous and next links stay in the section of the page. A page with no side menu has none.
	const { data } = route.entry;
	if (data.template === 'splash' || (data.prev === false && data.next === false)) {
		route.pagination = { prev: undefined, next: undefined };
		return;
	}
	const section = currentSection(route.sidebar);
	if (!section) return;
	const sequence = linksOf(section.entries).filter((link) => link.href.startsWith('/') && !isWip(link));
	const index = sequence.findIndex((link) => link.isCurrent);
	if (index === -1) return;
	route.pagination = {
		prev: data.prev === false ? undefined : sequence[index - 1],
		next: data.next === false ? undefined : sequence[index + 1],
	};
});
