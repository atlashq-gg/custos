import { defineCollection } from 'astro:content';
import { i18nLoader } from '@astrojs/starlight/loaders';
import { docsSchema, i18nSchema } from '@astrojs/starlight/schema';
import { repositoryDocs } from 'site-sources';
import { pageSchema, siteStringsSchema } from 'site-theme/schema';
import { sources } from './sources.ts';

export const collections = {
	docs: defineCollection({
		loader: repositoryDocs(sources),
		schema: docsSchema({ extend: pageSchema }),
	}),
	i18n: defineCollection({
		loader: i18nLoader(),
		schema: i18nSchema({ extend: siteStringsSchema }),
	}),
};
