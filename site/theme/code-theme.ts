import { ExpressiveCodeTheme } from '@astrojs/starlight/expressive-code';

/** The light code theme of the design system: three token colors on the `key` surface. */
export const codeTheme = new ExpressiveCodeTheme({
	name: 'site-daylight',
	type: 'light',
	colors: {
		'editor.background': '#f8f4ee',
		'editor.foreground': '#1b1b1b',
		'editor.selectionBackground': '#e3d8ca',
	},
	tokenColors: [
		{ scope: ['comment', 'punctuation.definition.comment'], settings: { foreground: '#50483f', fontStyle: 'italic' } },
		{
			scope: ['keyword', 'storage', 'support.function', 'entity.name.function', 'constant.language'],
			settings: { foreground: '#a8380f' },
		},
		{
			scope: ['entity.name', 'variable.other.property', 'support.type.property-name', 'entity.other.attribute-name', 'meta.object-literal.key'],
			settings: { foreground: '#576a4f' },
		},
		{ scope: ['string', 'constant.numeric'], settings: { foreground: '#7a5a3c' } },
	],
});
