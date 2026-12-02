import { defineCollection } from 'astro:content';
import { i18nLoader } from '@astrojs/starlight/loaders';
import { docsSchema, i18nSchema } from '@astrojs/starlight/schema';
import { glob } from 'astro/loaders';
import { repositoryDocs } from 'site-sources';
import { pageSchema, siteStringsSchema } from 'site-theme/schema';
import { directoryEntry } from './directory.ts';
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
	directory: defineCollection({
		loader: glob({ pattern: '*.yaml', base: './src/content/directory' }),
		schema: directoryEntry,
	}),
};
