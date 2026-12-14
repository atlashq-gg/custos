import type { StarlightPlugin } from '@astrojs/starlight/types';
import type { ViteUserConfig } from 'astro';
import { codeTheme } from './code-theme.ts';
import en from './i18n/en.json' with { type: 'json' };
import { languageScript } from './language.js';
import { isSatteriProcessor } from '@astrojs/markdown-satteri';
import { tableBoxPlugin } from './table-box.js';

/** A link of the header or the footer. `key` names its text in the i18n files of the site. */
export interface NavLink {
	key: string;
	link: string;
}

export interface ThemeOptions {
	/** The section links of the header, in order. */
	nav: NavLink[];
	/** The one primary action of the header. */
	action: NavLink;
	/** The link to the other site. Its text is the i18n key `site.other`. Without it, the header
	 * shows no such link. */
	otherSite?: string;
	/** The links of the footer, in order. */
	footer: NavLink[];
}

const CONFIG_ID = 'virtual:site-theme/config';

// The font packages hold CSS only. Vite must bundle them: Node cannot import a CSS file in the dev
// server.
const FONTS = [
	'@fontsource-variable/figtree',
	'@fontsource-variable/gabarito',
	'@fontsource-variable/jetbrains-mono',
];

/** The Starlight plugin of the look that the Custos and Optio sites share. */
export default function siteTheme(options: ThemeOptions): StarlightPlugin {
	return {
		name: 'site-theme',
		hooks: {
			'i18n:setup'({ injectTranslations }) {
				injectTranslations({ en });
			},
			'config:setup'({ config, updateConfig, addRouteMiddleware, addIntegration }) {
				const locales = Object.entries(config.locales ?? { root: { lang: 'en' } }).map(
					([prefix, locale]) => ({ prefix: prefix === 'root' ? '' : prefix, lang: locale.lang ?? prefix })
				);
				const script = languageScript(locales);

				updateConfig({
					customCss: [
						...FONTS,
						'site-theme/styles/tokens.css',
						'site-theme/styles/theme.css',
						...(config.customCss ?? []),
					],
					components: {
						PageFrame: 'site-theme/overrides/PageFrame.astro',
						Header: 'site-theme/overrides/Header.astro',
						Sidebar: 'site-theme/overrides/Sidebar.astro',
						TwoColumnContent: 'site-theme/overrides/TwoColumnContent.astro',
						PageSidebar: 'site-theme/overrides/PageSidebar.astro',
						ContentPanel: 'site-theme/overrides/ContentPanel.astro',
						PageTitle: 'site-theme/overrides/PageTitle.astro',
						Hero: 'site-theme/overrides/Hero.astro',
						Footer: 'site-theme/overrides/Footer.astro',
						Pagination: 'site-theme/overrides/Pagination.astro',
						ThemeProvider: 'site-theme/overrides/ThemeProvider.astro',
						ThemeSelect: 'site-theme/overrides/Empty.astro',
						...config.components,
					},
					head: [...(config.head ?? []), ...(script ? [{ tag: 'script' as const, content: script }] : [])],
					expressiveCode: {
						themes: [codeTheme],
						useStarlightUiThemeColors: false,
						useStarlightDarkModeSwitch: false,
						styleOverrides: {
							borderRadius: 'var(--radius-md)',
							borderWidth: '0px',
							codeFontFamily: 'var(--font-mono)',
							codeFontSize: '14px',
							codeLineHeight: '1.65',
							uiFontFamily: 'var(--font-body)',
							frames: {
								editorBackground: 'var(--key)',
								terminalBackground: 'var(--key)',
								editorTabBarBackground: 'var(--sheet-soft)',
								terminalTitlebarBackground: 'var(--sheet-soft)',
								terminalTitlebarForeground: 'var(--mute)',
								terminalTitlebarDotsOpacity: '0',
								editorActiveTabBackground: 'var(--sheet-soft)',
								editorActiveTabForeground: 'var(--mute)',
								editorActiveTabIndicatorTopColor: 'transparent',
								editorTabBarBorderBottomColor: 'transparent',
								frameBoxShadowCssValue: 'none',
								inlineButtonBackground: 'var(--sheet-soft)',
								inlineButtonForeground: 'var(--ink)',
								inlineButtonBorder: 'transparent',
								tooltipSuccessBackground: 'var(--green)',
								tooltipSuccessForeground: 'var(--on-green)',
							},
						},
					},
				});

				addRouteMiddleware({ entrypoint: 'site-theme/route-middleware', order: 'post' });

				addIntegration({
					name: 'site-theme/config',
					hooks: {
						'astro:config:setup'({ config: astroConfig, updateConfig: updateAstroConfig }) {
							const plugin: NonNullable<ViteUserConfig['plugins']>[number] = {
								name: 'site-theme/config',
								resolveId: (id: string) => (id === CONFIG_ID ? `\0${CONFIG_ID}` : undefined),
								load: (id: string) =>
									id === `\0${CONFIG_ID}` ? `export default ${JSON.stringify(options)};` : undefined,
							};
							updateAstroConfig({ vite: { plugins: [plugin], ssr: { noExternal: FONTS } } });
							const processor = astroConfig.markdown.processor;
							if (isSatteriProcessor(processor)) processor.options.hastPlugins.push(tableBoxPlugin());
						},
					},
				});
			},
		},
	};
}
