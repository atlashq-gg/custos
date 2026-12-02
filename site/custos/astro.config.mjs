// @ts-check
import starlight from '@astrojs/starlight';
import { defineConfig } from 'astro/config';
import siteTheme from 'site-theme';

// The sidebar lists each page of the site map. A page with no content yet shows as WIP. Each
// top-level group is one section of the site; the side menu shows the section of the page.
export default defineConfig({
	site: 'https://custos.atlashq.gg',
	trailingSlash: 'always',
	integrations: [
		starlight({
			title: 'Custos',
			defaultLocale: 'root',
			locales: { root: { label: 'English', lang: 'en' } },
			favicon: '/favicon.svg',
			lastUpdated: false,
			pagination: true,
			credits: false,
			sidebar: [
				{
					label: 'About Custos',
					items: [
						{ label: 'Features', link: '/features/' },
						{ label: 'Download', link: '/download/' },
						{ label: 'FAQ', link: '/faq/' },
						{ label: 'Release notes', link: '/releases/' },
					],
				},
				{
					label: 'Start here',
					items: [
						{ label: 'With the default service (Optio)', link: '/start/default-service/' },
						{ label: "With your regiment's service", link: '/start/your-service/' },
					],
				},
				{
					label: 'Guides',
					items: [
						{ label: 'Install, update, remove', link: '/guides/install/' },
						{ label: 'Does it run on my PC?', link: '/guides/requirements/' },
						{ label: 'Sign in and out', link: '/guides/sign-in/' },
						{ label: 'What Custos sends, and when', link: '/guides/uploads/' },
						{ label: 'The overlay', link: '/guides/overlay/' },
						{ label: 'Messages on your screen', link: '/guides/messages/' },
						{ label: 'Ask a question', link: '/guides/ask/' },
						{ label: 'Settings file', link: '/guides/settings/' },
						{ label: 'Fix a problem', link: '/guides/problems/' },
						{ label: 'Is Custos safe?', link: '/guides/safety/' },
						{ label: 'Privacy', link: '/guides/privacy/' },
					],
				},
				{
					label: 'For regiments',
					items: [
						{ label: 'Choose a service', link: '/regiments/choose/' },
						{ label: 'Your own service, in plain words', link: '/regiments/own-service/' },
					],
				},
				{
					label: 'Services',
					items: [
						{ label: 'Directory', link: '/services/directory/' },
						{ label: 'List your service', link: '/services/list/' },
					],
				},
				{
					label: 'Developers',
					items: [
						{ label: 'Overview', link: '/developers/' },
						{ label: 'First upload', link: '/developers/first-upload/' },
						{
							label: 'Specification',
							items: [
								{ label: 'Introduction', link: '/developers/specification/' },
								{ label: 'Discovery', link: '/developers/specification/discovery/' },
								{ label: 'Authentication', link: '/developers/specification/authentication/' },
								{ label: 'Upload', link: '/developers/specification/upload/' },
								{ label: 'Versioning', link: '/developers/specification/versioning/' },
								{ label: 'Stream', link: '/developers/specification/stream/' },
								{ label: 'Query', link: '/developers/specification/query/' },
								{ label: 'Changes', link: '/developers/specification/changes/' },
							],
						},
						{ label: 'Request examples', link: '/developers/request-examples/' },
						{ label: 'Schemas', link: '/developers/schemas/' },
						{ label: 'Login and identity providers', link: '/developers/login/' },
						{ label: 'Test with Custos', link: '/developers/test/' },
						{ label: 'Conformance checklist', link: '/developers/conformance/' },
						{ label: 'Document your service', link: '/developers/document-your-service/' },
						{ label: 'Reference implementation', link: '/developers/reference-implementation/' },
					],
				},
				{
					label: 'Project',
					items: [
						{ label: 'Contribute', link: '/project/contribute/' },
						{ label: 'Licences and legal', link: '/project/legal/' },
						{ label: 'Security', link: '/project/security/' },
					],
				},
			],
			plugins: [
				siteTheme({
					nav: [
						{ key: 'nav.start', link: '/start/default-service/' },
						{ key: 'nav.guides', link: '/guides/install/' },
						{ key: 'nav.regiments', link: '/regiments/choose/' },
						{ key: 'nav.developers', link: '/developers/' },
					],
					action: { key: 'nav.download', link: '/download/' },
					otherSite: 'https://optio.atlashq.gg/',
					footer: [
						{ key: 'footer.features', link: '/features/' },
						{ key: 'footer.download', link: '/download/' },
						{ key: 'footer.guides', link: '/guides/install/' },
						{ key: 'footer.faq', link: '/faq/' },
						{ key: 'footer.services', link: '/services/directory/' },
						{ key: 'footer.releases', link: '/releases/' },
						{ key: 'footer.privacy', link: '/guides/privacy/' },
						{ key: 'footer.security', link: '/project/security/' },
						{ key: 'footer.licences', link: '/project/legal/' },
						{ key: 'footer.contribute', link: '/project/contribute/' },
						{ key: 'footer.github', link: 'https://github.com/atlashq-gg/custos' },
						{ key: 'footer.discord', link: '#discord-link' },
					],
				}),
			],
		}),
	],
});
