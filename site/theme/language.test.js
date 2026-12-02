import assert from 'node:assert/strict';
import { test } from 'node:test';
import { languageScript, prefixOf, selectLanguage } from './language.js';

const locales = [
	{ prefix: '', lang: 'en' },
	{ prefix: 'fr', lang: 'fr' },
	{ prefix: 'pt-br', lang: 'pt-BR' },
];

test('one locale never redirects', () => {
	assert.equal(selectLanguage([locales[0]], '/players/', null, ['fr']), null);
	assert.equal(languageScript([locales[0]]), '');
});

test('the default language needs no redirect', () => {
	assert.equal(selectLanguage(locales, '/players/', null, ['en-GB', 'fr']), null);
	assert.equal(selectLanguage(locales, '/players/', null, []), null);
	assert.equal(selectLanguage(locales, '/players/', null, ['de']), null);
});

test('a browser language selects its locale', () => {
	assert.equal(selectLanguage(locales, '/players/', null, ['fr-CA', 'en']), '/fr/players/');
	assert.equal(selectLanguage(locales, '/', null, ['pt-BR']), '/pt-br/');
	assert.equal(selectLanguage(locales, '/', null, ['pt']), '/pt-br/');
});

test('the first supported browser language wins', () => {
	assert.equal(selectLanguage(locales, '/players/', null, ['de', 'fr', 'en']), '/fr/players/');
});

test('the stored selection wins over the browser', () => {
	assert.equal(selectLanguage(locales, '/fr/players/', '', ['fr']), '/players/');
	assert.equal(selectLanguage(locales, '/players/', 'fr', ['en']), '/fr/players/');
	assert.equal(selectLanguage(locales, '/fr/players/', 'fr', ['en']), null);
});

test('an unknown stored value falls back to the browser', () => {
	assert.equal(selectLanguage(locales, '/players/', 'xx', ['fr']), '/fr/players/');
});

test('the prefix of a path', () => {
	assert.equal(prefixOf(locales, '/fr/players/'), 'fr');
	assert.equal(prefixOf(locales, '/players/'), '');
	assert.equal(prefixOf(locales, '/'), '');
});

test('the inline script parses', () => {
	assert.doesNotThrow(() => new Function(languageScript(locales)));
});
