// Selection of the page language. The site serves the default language at the root paths and
// each other language below a prefix, for example /fr/players/. On each page load, the inline
// script sends the reader to the same page in the selected language:
//
//   1. the language that the reader selected in the language menu, if any;
//   2. else the first browser language that the site supports;
//   3. else the default language.
//
// `languageScript` serializes `selectLanguage` into the page, so it must not use names from
// outside its own body.

/**
 * @typedef {{ prefix: string, lang: string }} Locale
 * `prefix` is the path segment of the locale, or "" for the root locale.
 */

/** The key in localStorage that holds the prefix of the language that the reader selected. */
export const STORAGE_KEY = 'site-locale';

/**
 * Gives the path of the same page in the selected language, or null if the page is in that
 * language already.
 *
 * @param {Locale[]} locales The locales of the site. The first one is the default.
 * @param {string} pathname The path of the current page.
 * @param {string | null} stored The prefix that the reader selected, if any.
 * @param {readonly string[]} browser The languages of the browser, by preference.
 * @returns {string | null}
 */
export function selectLanguage(locales, pathname, stored, browser) {
	if (locales.length < 2) return null;

	const prefixed = locales.filter((locale) => locale.prefix !== '');
	const segment = pathname.split('/')[1] ?? '';
	const current = prefixed.find((locale) => locale.prefix === segment) ?? locales[0];

	const byPrefix = (prefix) => locales.find((locale) => locale.prefix === prefix);
	const byLang = (tag) => {
		const lower = tag.toLowerCase();
		return (
			locales.find((locale) => locale.lang.toLowerCase() === lower) ??
			locales.find((locale) => locale.lang.toLowerCase().split('-')[0] === lower.split('-')[0])
		);
	};

	const target =
		(stored !== null && byPrefix(stored)) ||
		browser.map(byLang).find((locale) => locale !== undefined) ||
		locales[0];
	if (target === current) return null;

	const rest = (current.prefix === '' ? pathname : pathname.slice(current.prefix.length + 1)) || '/';
	return target.prefix === '' ? rest : `/${target.prefix}${rest}`;
}

/**
 * Gives the prefix of the locale of a path.
 *
 * @param {Locale[]} locales
 * @param {string} pathname
 */
export function prefixOf(locales, pathname) {
	const segment = pathname.split('/')[1] ?? '';
	return locales.some((locale) => locale.prefix !== '' && locale.prefix === segment) ? segment : '';
}

/**
 * Gives the inline script for the head of each page. With one locale, the script is empty.
 *
 * @param {Locale[]} locales
 */
export function languageScript(locales) {
	if (locales.length < 2) return '';
	return `(() => {
const locales = ${JSON.stringify(locales)};
const key = ${JSON.stringify(STORAGE_KEY)};
const prefixOf = ${prefixOf.toString()};
const selectLanguage = ${selectLanguage.toString()};
let stored = null;
try { stored = localStorage.getItem(key); } catch {}
const target = selectLanguage(locales, location.pathname, stored, navigator.languages ?? []);
if (target !== null) location.replace(target + location.search + location.hash);
document.addEventListener('change', (event) => {
	const select = event.target.closest?.('starlight-lang-select select');
	if (!select) return;
	try { localStorage.setItem(key, prefixOf(locales, new URL(select.value, location.href).pathname)); } catch {}
});
})();`;
}
