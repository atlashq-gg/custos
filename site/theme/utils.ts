import type { StarlightRouteData } from '@astrojs/starlight/route-data';

type Entry = StarlightRouteData['sidebar'][number];
export type Group = Extract<Entry, { type: 'group' }>;
export type Link = Extract<Entry, { type: 'link' }>;

/** The path of a site link in the locale of the page. */
export function localize(link: string, locale: string | undefined): string {
	return locale && link.startsWith('/') ? `/${locale}${link}` : link;
}

function hasCurrent(entry: Entry): boolean {
	return entry.type === 'link' ? entry.isCurrent : entry.entries.some(hasCurrent);
}

/** The top-level sidebar group (a section of the site) that holds the current page. */
export function currentSection(sidebar: Entry[]): Group | undefined {
	return sidebar.find((entry): entry is Group => entry.type === 'group' && hasCurrent(entry));
}

/** The links of a group, nested groups included. */
export function linksOf(entries: Entry[]): Link[] {
	return entries.flatMap((entry) => (entry.type === 'link' ? [entry] : linksOf(entry.entries)));
}

/** Whether a sidebar link has no page yet. The route middleware marks these. */
export function isWip(link: Link): boolean {
	return 'data-wip' in link.attrs;
}

/** Path data of the line icons: 24px grid, stroke 2. */
export const icons = {
	right: 'M5 12h14M13 6l6 6-6 6',
	left: 'M19 12H5M11 6l-6 6 6 6',
	external: 'M7 17 17 7M8 7h9v9',
	down: 'M6 9l6 6 6-6',
	menu: 'M4 7h16M4 12h16M4 17h16',
	info: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 11v5M12 8h.01',
} as const;

/** Whether a link goes to another site. */
export function isExternal(href: string): boolean {
	return /^[a-z]+:\/\//i.test(href);
}

/**
 * The target of a header or footer link. A link to a WIP page goes to the first page with
 * content in the same section (`fallback`), or nowhere (`undefined`).
 */
export function resolveLink(
	sidebar: StarlightRouteData['sidebar'],
	href: string,
	fallback: boolean
): string | undefined {
	const findSection = (entries: Entry[]): Link[] | undefined => {
		for (const entry of entries) {
			if (entry.type !== 'group') continue;
			const own = linksOf(entry.entries);
			if (own.some((link) => link.href === href)) return own;
		}
		return undefined;
	};
	const section = findSection(sidebar);
	const link = section?.find((candidate) => candidate.href === href);
	if (!link || !isWip(link)) return href;
	return fallback ? section?.find((candidate) => !isWip(candidate))?.href : undefined;
}
